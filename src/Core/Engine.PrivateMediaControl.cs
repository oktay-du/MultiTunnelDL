namespace MultiTunnelDL.Core;

public sealed partial class Engine
{
    private sealed record PrivateMediaEntry(string Root,PrivateMediaProfile Service,PrivateMediaBrowseRequest Request,PrivateMediaView View,DateTimeOffset Until);
    private sealed class PrivateMediaOperation(string id,CancellationTokenSource stop)
    {
        internal readonly string Id=id;
        internal readonly CancellationTokenSource Stop=stop;
        internal Task? Work;
    }
    private readonly Dictionary<string,PrivateMediaEntry> privateMediaBrowses=new(StringComparer.Ordinal);
    private readonly SemaphoreSlim privateMediaActions=new(1,1);
    private PrivateMediaOperation? privateMediaDownload;
    private PrivateMediaDownloadStatus privateMediaDownloadStatus=new();
    internal event Action<PrivateMediaPlayLaunch>? PrivateMediaPlayRequested;
    public PrivateMediaProfileView[] PrivateMediaProfiles(){TvLibrary.Require();lock(gate)return state.PrivateMediaProfiles.Select(item=>item.View).ToArray();}
    public static PrivateMediaProfileView[] SavedPrivateMediaProfiles(){TvLibrary.Require();return Storage.Read().PrivateMediaProfiles.Select(item=>item.View).ToArray();}
    public async Task<PrivateMediaDiscovered[]> DiscoverPrivateMedia(PrivateMediaDiscoverRequest request,CancellationToken token)
    {
        TvLibrary.Require();
        if(offlineFixture||!request.Confirm||request.Seconds is <3 or >15)throw new FormatException(I18n.Diagnostic("Confirm the short search for the chosen media protocol.", "579cc1abcf7d"));
        _=PrivateMediaControl.DefaultPort(request.Kind);RequireNetworkAction("https","fetch");
        string root=Storage.Root;var link=LocalLink.Select(request.Adapter,request.AdapterId);
        if(request.Kind!="lms"&&!link.View.Multicast)throw new IOException(I18n.Diagnostic("The selected adapter does not support local multicast recognition.", "1168c66adc88"));
        using var stop=CancellationTokenSource.CreateLinkedTokenSource(token,lifetime.Token);
        return await PrivateMediaDiscovery.Discover(link,request.Kind,request.Seconds,()=>!LocalUsers.Locked&&Storage.Root==root&&
            !lifetime.IsCancellationRequested&&AllowsNetworkAction("https","fetch"),stop.Token).ConfigureAwait(false);
    }
    public async Task<PrivateMediaDiscovered[]> DiscoverPrivateFiles(PrivateFileDiscoverRequest request,CancellationToken token)
    {
        TvLibrary.Require();
        string kind=request.Kind?.Trim().ToLowerInvariant()??"";
        if(offlineFixture||!request.Confirm||!PrivateFileDiscovery.Supported(kind)||request.Seconds<3||
            request.Seconds>(kind=="syncthing"?90:15))
            throw new FormatException(I18n.Diagnostic("Confirm local recognition for the selected file log.", "7013eaa8fea5"));
        RequireNetworkAction("https","fetch");
        string root=Storage.Root;var link=LocalLink.Select(request.Adapter,request.AdapterId);
        if(!link.View.Multicast&&(kind!="syncthing"||link.IsIpv6))throw new IOException(I18n.Diagnostic("The selected adapter does not support local multicast recognition.", "1168c66adc88"));
        using var stop=CancellationTokenSource.CreateLinkedTokenSource(token,lifetime.Token);
        return await PrivateFileDiscovery.Discover(link,kind,request.Seconds,()=>!LocalUsers.Locked&&Storage.Root==root&&
            !lifetime.IsCancellationRequested&&AllowsNetworkAction("https","fetch"),stop.Token).ConfigureAwait(false);
    }
    public PrivateMediaProfileView SavePrivateMediaProfile(PrivateMediaProfileRequest request)
    {
        TvLibrary.Require();
        string kind=PrivateMediaControl.Text(request.Kind,16).Trim().ToLowerInvariant();int defaultPort=PrivateMediaControl.DefaultPort(kind);
        int port=request.Port==0?defaultPort:request.Port;
        if(!request.Confirm||!request.Plain||port is <1 or >65535)throw new FormatException(I18n.Diagnostic("Confirm the selected local media endpoint and its unencrypted protocol.", "235c2b0268a6"));
        string name=AirDropProtocol.DisplayName(request.Name,80);
        var link=LocalLink.Select(request.Adapter,request.AdapterId);var peer=link.Peer(request.Peer);
        lock(gate)
        {
            var old=state.PrivateMediaProfiles;var previous=request.Id==null?null:old.FirstOrDefault(item=>item.Id==request.Id);
            if(request.Id!=null&&previous==null||previous==null&&old.Count>=128)throw new FormatException(I18n.Diagnostic("Media profile missing or the list is full.", "046ce8974a20"));
            bool same=previous!=null&&previous.Kind==kind&&previous.Peer==peer.ToString()&&previous.Port==port&&previous.AdapterId==link.View.Id;
            string password=kind is "mpd" or "daap" or "dacp" or "lms"?request.Password??(same?previous!.Password:""):"";
            password=PrivateMediaControl.Text(password,256);
            string? username=kind=="lms"?PrivateMediaControl.Text(request.Username??(same?previous!.Username:null),256).Trim():null;
            if(username?.Contains(':')==true||kind=="lms"&&password.Length>0&&string.IsNullOrEmpty(username))
                throw new FormatException(I18n.Diagnostic("Enter a username without colon for the LMS login.", "5925b30f6ca9"));
            string? pairing=kind=="dacp"?request.PairingCode??(same?previous!.PairingCode:null):null;
            if(pairing!=null)
            {
                pairing=pairing.Trim().ToUpperInvariant();if(pairing.StartsWith("0X",StringComparison.Ordinal))pairing=pairing[2..];
                if(pairing.Length==0)pairing=null;
                else if(pairing.Length!=16||!pairing.All(char.IsAsciiHexDigit))throw new FormatException(I18n.Diagnostic("Specify an existing 64-bit DACP coupling ID.", "6d04777c08bd"));
            }
            var updated=new PrivateMediaProfile(previous?.Id??Guid.NewGuid().ToString("N"),name,kind,link.View.Address,link.View.Id,peer.ToString(),port,password,true,pairing,username);
            state.PrivateMediaProfiles=old.Where(item=>item.Id!=updated.Id).Append(updated).ToList();
            try{Storage.Save(state);}catch{state.PrivateMediaProfiles=old;throw;}
            DiscardPrivateMediaBrowses(updated.Id);return updated.View;
        }
    }
    private void DiscardPrivateMediaBrowses(string id)
    {
        foreach(string key in privateMediaBrowses.Where(entry=>entry.Value.Service.Id==id).Select(entry=>entry.Key).ToArray())privateMediaBrowses.Remove(key);
    }
    public bool ForgetPrivateMediaProfile(PrivateMediaForget request)
    {
        TvLibrary.Require();if(!request.Confirm)throw new FormatException(I18n.Diagnostic("Remove the saved media profile.", "0ba25fd6ea14"));
        lock(gate)
        {
            var old=state.PrivateMediaProfiles;if(!old.Any(item=>item.Id==request.Id))return false;
            state.PrivateMediaProfiles=old.Where(item=>item.Id!=request.Id).ToList();
            try{Storage.Save(state);}catch{state.PrivateMediaProfiles=old;throw;}
            DiscardPrivateMediaBrowses(request.Id);return true;
        }
    }
    private PrivateMediaProfile PrivateMediaService(string id)
    {lock(gate)return state.PrivateMediaProfiles.FirstOrDefault(item=>item.Id==id)??throw new FormatException(I18n.Diagnostic("Select media device profile.", "d9d54fc34ff3"));}
    private bool PrivateMediaAllowed(string root,PrivateMediaProfile service,bool write)
    {
        if(LocalUsers.Locked||Storage.Root!=root||lifetime.IsCancellationRequested)return false;
        lock(gate)return state.PrivateMediaProfiles.Contains(service)&&NetworkPermits(state.Settings,"https","fetch")&&
            (!write||NetworkPermits(state.Settings,"https","offer"));
    }
    private PrivateMediaView RememberPrivateMedia(string root,PrivateMediaProfile service,PrivateMediaBrowseRequest request,PrivateMediaView view)
    {
        lock(gate)
        {
            TvLibrary.Require(root);if(!PrivateMediaAllowed(root,service,false))throw new IOException(I18n.Diagnostic("Media device profile has been changed.", "1af20740f48f"));
            var now=DateTimeOffset.UtcNow;
            foreach(string key in privateMediaBrowses.Where(item=>item.Value.Until<=now).Select(item=>item.Key).ToArray())privateMediaBrowses.Remove(key);
            if(privateMediaBrowses.Count>=256)privateMediaBrowses.Remove(privateMediaBrowses.MinBy(item=>item.Value.Until).Key);
            view=view with{Revision=Guid.NewGuid().ToString("N")};
            privateMediaBrowses[view.Revision]=new(root,service,request,view,now.AddMinutes(5));return view;
        }
    }
    private PrivateMediaEntry PrivateMediaReviewed(string id,string revision)
    {
        lock(gate)
        {
            if(!privateMediaBrowses.TryGetValue(revision,out var entry)||entry.Service.Id!=id||entry.Until<=DateTimeOffset.UtcNow||
                !PrivateMediaAllowed(entry.Root,entry.Service,false))throw new IOException(I18n.Diagnostic("Reload media device and selection.", "3e60142264ff"));
            return entry;
        }
    }
    private static async Task<PrivateMediaView> ReadPrivateMedia(PrivateMediaProfile service,PrivateMediaBrowseRequest request,
        Func<bool> allowed,CancellationToken token)
    {
        if(!allowed())throw new IOException(I18n.Diagnostic("Media device release has been revoked.", "c1708d09a63e"));
        var link=LocalLink.Select(service.Adapter,service.AdapterId);var peer=link.Peer(service.Peer);
        return service.Kind switch
        {
            "snapcast"=>await PrivateMediaControl.SnapRead(service,link,peer,allowed,token).ConfigureAwait(false),
            "mpd"=>await PrivateMediaControl.MpdRead(service,link,peer,request,allowed,token).ConfigureAwait(false),
            "daap"=>await PrivateMediaControl.DaapRead(service,link,peer,request,allowed,token).ConfigureAwait(false),
            "dacp"=>await PrivateMediaControl.DacpRead(service,link,peer,allowed,token).ConfigureAwait(false),
            "roku"=>await PrivateMediaControl.RokuRead(service,link,peer,allowed,token).ConfigureAwait(false),
            "soundbridge"=>await PrivateMediaControl.RcpRead(service,link,peer,request,allowed,token).ConfigureAwait(false),
            "sonos"=>await PrivateMediaControl.SonosRead(service,link,peer,request,allowed,token).ConfigureAwait(false),
            "lms"=>await PrivateMediaControl.LmsRead(service,link,peer,request,allowed,token).ConfigureAwait(false),
            _=>throw new FormatException(I18n.Diagnostic("Unknown media protocol.", "aaa850d756e2"))
        };
    }
    public async Task<PrivateMediaView> BrowsePrivateMedia(PrivateMediaBrowseRequest request,CancellationToken token)
    {
        TvLibrary.Require();if(offlineFixture||!request.Confirm)throw new FormatException(I18n.Diagnostic("Confirm the retrieval of the selected private media device.", "18b60527ed03"));
        var service=PrivateMediaService(request.Profile);string root=Storage.Root;
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(token,lifetime.Token);timeout.CancelAfter(TimeSpan.FromSeconds(25));
        var actual=request with{Path=PrivateMediaControl.Text(request.Path,2048),Query=PrivateMediaControl.Text(request.Query,192)};
        var view=await ReadPrivateMedia(service,actual,()=>PrivateMediaAllowed(root,service,false),timeout.Token).ConfigureAwait(false);
        return RememberPrivateMedia(root,service,actual,view);
    }
    public async Task<PrivateMediaResult> ControlPrivateMedia(PrivateMediaAction request,CancellationToken token)
    {
        TvLibrary.Require();if(offlineFixture||!request.Confirm)throw new FormatException(I18n.Diagnostic("Confirm the specific media device action.", "11e6b088a916"));
        await privateMediaActions.WaitAsync(token).ConfigureAwait(false);
        try
        {
            var entry=PrivateMediaReviewed(request.Profile,request.Revision);var service=entry.Service;
            bool Allowed()=>PrivateMediaAllowed(entry.Root,service,true);
            using var timeout=CancellationTokenSource.CreateLinkedTokenSource(token,lifetime.Token);timeout.CancelAfter(TimeSpan.FromSeconds(50));
            var fresh=await ReadPrivateMedia(service,entry.Request,Allowed,timeout.Token).ConfigureAwait(false);
            var link=LocalLink.Select(service.Adapter,service.AdapterId);var peer=link.Peer(service.Peer);
            lock(gate)
            {
                if(!Allowed()||!privateMediaBrowses.Remove(request.Revision))throw new IOException(I18n.Diagnostic("Media device release has been changed.", "10e292ca4613"));
            }
            switch(service.Kind)
            {
                case "snapcast":await PrivateMediaControl.SnapApply(service,link,peer,entry.View,fresh,request,Allowed,timeout.Token).ConfigureAwait(false);break;
                case "mpd":await PrivateMediaControl.MpdApply(service,link,peer,entry.View,fresh,request,Allowed,timeout.Token).ConfigureAwait(false);break;
                case "dacp":await PrivateMediaControl.DacpApply(service,link,peer,entry.View,fresh,request,Allowed,timeout.Token).ConfigureAwait(false);break;
                case "roku":await PrivateMediaControl.RokuApply(service,link,peer,entry.View,fresh,request,Allowed,timeout.Token).ConfigureAwait(false);break;
                case "soundbridge":
                    await PrivateMediaControl.RcpApply(service,link,peer,entry.View,fresh,request,Allowed,timeout.Token).ConfigureAwait(false);
                    if(request.Action is "stop" or "clear" or "play-preset" or "play-one" or "play-list" or "disconnect-server")
                        await CloseSoundBridgeOffer(service.Id).ConfigureAwait(false);
                    break;
                case "sonos":await PrivateMediaControl.SonosApply(service,link,peer,entry.View,fresh,request,Allowed,timeout.Token).ConfigureAwait(false);break;
                case "lms":await PrivateMediaControl.LmsApply(service,link,peer,entry.View,fresh,request,Allowed,timeout.Token).ConfigureAwait(false);break;
                default:throw new FormatException(I18n.Diagnostic("Use file retrieval for this media library.", "f5e2713b652e"));
            }
            try
            {
                var updated=await ReadPrivateMedia(service,entry.Request,Allowed,timeout.Token).ConfigureAwait(false);
                return new(true,RememberPrivateMedia(entry.Root,service,entry.Request,updated));
            }
            catch(Exception error)when(error is not OutOfMemoryException){return new(true,null,"Reload device status.");}
        }
        finally{privateMediaActions.Release();}
    }
    public PrivateMediaDownloadStatus PrivateMediaDownloadCurrent(){TvLibrary.Require();lock(gate)return privateMediaDownloadStatus;}
    private static PrivateMediaRow ReviewedMusicTrack(PrivateMediaEntry entry,string id,bool artwork=false)
    {
        var row=entry.View.Rows.SingleOrDefault(item=>item.Id==id&&
            (entry.Service.Kind=="daap"&&item.Type=="track"||entry.Service.Kind=="lms"&&item.Type=="lms-track"&&
                (artwork||PrivateMediaControl.LmsPlayable(item))));
        return row??throw new FormatException(I18n.Diagnostic("Select a visible music track with suitable media format.", "13f04c1a84fd"));
    }
    internal PrivateMediaPlayLaunch ReviewPrivateMediaPlay(PrivateMediaPlayRequest request)
    {
        TvLibrary.Require();
        if(offlineFixture||!request.Confirm)throw new FormatException(I18n.Diagnostic("Confirm the selected music track for playback.", "57b7afca1dc8"));
        var entry=PrivateMediaReviewed(request.Profile,request.Revision);
        var track=ReviewedMusicTrack(entry,request.Track);
        return new(entry.Root,request,track.Name);
    }
    public bool SubmitPrivateMediaPlay(PrivateMediaPlayRequest request)
    {
        var launch=ReviewPrivateMediaPlay(request);
        var handler=PrivateMediaPlayRequested??throw new IOException(I18n.Diagnostic("For music playback, open the desktop app.", "9f79aeeaafc0"));
        handler(launch);return true;
    }
    internal async Task<(byte[] Bytes,string Mime,string Title,string Root,string Kind)> ReadPrivateMediaArtwork(PrivateMediaArtworkRequest request,CancellationToken token)
    {
        TvLibrary.Require();
        if(offlineFixture||!request.Confirm)throw new FormatException(I18n.Diagnostic("Confirm the selected music cover.", "ea7d1241553a"));
        PrivateMediaEntry entry;PrivateMediaRow track;
        lock(gate)
        {
            entry=PrivateMediaReviewed(request.Profile,request.Revision);
            track=ReviewedMusicTrack(entry,request.Track,true);
        }
        bool Allowed()=>PrivateMediaAllowed(entry.Root,entry.Service,false);
        using var stop=CancellationTokenSource.CreateLinkedTokenSource(token,lifetime.Token);stop.CancelAfter(TimeSpan.FromSeconds(45));
        var service=entry.Service;var link=LocalLink.Select(service.Adapter,service.AdapterId);var peer=link.Peer(service.Peer);
        var fresh=await ReadPrivateMedia(service,entry.Request,Allowed,stop.Token).ConfigureAwait(false);
        if(!fresh.Rows.Contains(track))throw new IOException("The confirmed music title has been changed.");
        var result=await(service.Kind=="lms"?PrivateMediaControl.LmsArtwork(service,link,peer,track,Allowed,stop.Token):
            PrivateMediaControl.DaapArtwork(service,link,peer,track,Allowed,stop.Token)).ConfigureAwait(false);
        if(!Allowed())throw new IOException(I18n.Diagnostic("Cover recall was revoked.", "ba2d0d225690"));
        return(result.Bytes,result.Mime,track.Name,entry.Root,service.Kind);
    }
    public async Task<PrivateMediaArtworkResult> ExportPrivateMediaArtwork(PrivateMediaArtworkRequest request,CancellationToken token)
    {
        var result=await ReadPrivateMediaArtwork(request,token).ConfigureAwait(false);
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
            if(!matches||!Directory.Exists(directory)||File.Exists(target)||Directory.Exists(target)||
                new DriveInfo(Path.GetPathRoot(directory)!).AvailableFreeSpace<result.Bytes.Length)
                throw new FormatException(I18n.Diagnostic("Select a new local cover destination with the appropriate file extension and free storage.", "956a5d7069aa"));
            string id=Guid.NewGuid().ToString("N"),staging=Path.Combine(directory,".mtdl-"+result.Kind+"-artwork-"+id+".part");
            bool created=false;
            try
            {
                await using(var output=new FileStream(staging,FileMode.CreateNew,FileAccess.Write,FileShare.None,65536,FileOptions.Asynchronous))
                {
                    created=true;await output.WriteAsync(result.Bytes,token).ConfigureAwait(false);
                    await output.FlushAsync(token).ConfigureAwait(false);output.Flush(true);
                }
                var receipt=PublishPrivateReceivedFile(result.Root,directory,staging,new(id,name,result.Bytes.Length,result.Mime,null),
                    hash,null,result.Kind,result.Kind.ToUpperInvariant()+"-Cover",token,false);
                saved=Path.Combine(directory,receipt.Name);created=false;
            }
            finally
            {
                if(created&&File.Exists(staging))
                    try{File.Delete(staging);}catch(IOException){}catch(UnauthorizedAccessException){}
            }
        }
        return new(request.Profile,request.Track,result.Mime,result.Bytes.Length,hash,saved);
    }
    internal async Task PlayReviewedPrivateMedia(PrivateMediaPlayLaunch launch,BroadcastSink sink,CancellationToken token)
    {
        TvLibrary.Require(launch.Root);var entry=PrivateMediaReviewed(launch.Request.Profile,launch.Request.Revision);
        var reviewed=ReviewPrivateMediaPlay(launch.Request);
        if(reviewed!=launch)throw new IOException(I18n.Diagnostic("The music playback selection has been changed.", "842348cce9a9"));
        var track=ReviewedMusicTrack(entry,launch.Request.Track);
        bool Allowed()=>PrivateMediaAllowed(entry.Root,entry.Service,false);
        using var stop=CancellationTokenSource.CreateLinkedTokenSource(token,lifetime.Token);stop.CancelAfter(TimeSpan.FromHours(4));
        try
        {
            var service=entry.Service;var link=LocalLink.Select(service.Adapter,service.AdapterId);var peer=link.Peer(service.Peer);
            using var preflight=CancellationTokenSource.CreateLinkedTokenSource(stop.Token);preflight.CancelAfter(TimeSpan.FromSeconds(25));
            var fresh=await ReadPrivateMedia(service,entry.Request,Allowed,preflight.Token).ConfigureAwait(false);
            if(!fresh.Rows.Contains(track))throw new IOException("The confirmed music title is no longer available.");
            await(service.Kind=="lms"?PrivateMediaControl.LmsPlay(service,link,peer,track,sink,Allowed,stop.Token):
                PrivateMediaControl.DaapPlay(service,link,peer,track,sink,Allowed,stop.Token)).ConfigureAwait(false);
        }
        finally{sink.Video.Dispose();sink.Audio.Dispose();}
    }
    public PrivateMediaDownloadStatus StartPrivateMediaDownload(PrivateMediaDownloadRequest request)
    {
        TvLibrary.Require();if(offlineFixture||!request.Confirm||request.MaximumBytes is <1 or >1099511627776L)
            throw new FormatException(I18n.Diagnostic("Confirm the exact music download and its size.", "fdd15d209204"));
        lock(gate)
        {
            var entry=PrivateMediaReviewed(request.Profile,request.Revision);
            var track=ReviewedMusicTrack(entry,request.Track);
            string directory=LocalShareFiles.ValidateLocalOutputDirectory(request.Directory),
                name=entry.Service.Kind=="lms"?PrivateMediaControl.LmsFileName(track):PrivateMediaControl.DaapFileName(track);
            if(track.Bytes>request.MaximumBytes)throw new IOException(I18n.Diagnostic("The music track exceeds the confirmed file size.", "70f83e7a2c00"));
            long minimumSpace=track.Bytes is >0?track.Bytes.Value:Math.Min(request.MaximumBytes,32*1024*1024L);
            if(!Directory.Exists(directory)||new DriveInfo(Path.GetPathRoot(directory)!).AvailableFreeSpace<minimumSpace)
                throw new IOException(I18n.Diagnostic("Receiving folder or free memory is not available.", "7582ac3bc7d2"));
            if(privateMediaDownload!=null)throw new IOException(I18n.Diagnostic("A music download is already running.", "eb9c3778284f"));
            var stop=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);stop.CancelAfter(TimeSpan.FromHours(4));
            var operation=new PrivateMediaOperation(Guid.NewGuid().ToString("N"),stop);privateMediaDownload=operation;
            privateMediaDownloadStatus=new(operation.Id,"connecting",request.Profile,name);
            operation.Work=Task.Run(()=>RunPrivateMediaDownload(operation,entry,track,name,directory,request.MaximumBytes));
            return privateMediaDownloadStatus;
        }
    }
    private async Task RunPrivateMediaDownload(PrivateMediaOperation operation,PrivateMediaEntry entry,PrivateMediaRow track,string name,string directory,long maximum)
    {
        string staging=Path.Combine(directory,".mtdl-"+entry.Service.Kind+"-"+operation.Id+".part");var token=operation.Stop.Token;
        bool Allowed()=>!token.IsCancellationRequested&&PrivateMediaAllowed(entry.Root,entry.Service,false);
        string stage="failed";string? issue=null;
        try
        {
            var service=entry.Service;var link=LocalLink.Select(service.Adapter,service.AdapterId);var peer=link.Peer(service.Peer);
            using var preflight=CancellationTokenSource.CreateLinkedTokenSource(token);preflight.CancelAfter(TimeSpan.FromSeconds(25));
            var fresh=await ReadPrivateMedia(service,entry.Request,Allowed,preflight.Token).ConfigureAwait(false);
            if(!fresh.Rows.Contains(track))throw new IOException("The confirmed music title has been changed.");
            if(!Allowed()||LocalShareFiles.ValidateLocalOutputDirectory(directory)!=directory)throw new IOException(I18n.Diagnostic("Music file retrieval has been revoked.", "015c6a48b89e"));
            void Progress(long bytes,long? total)
            {
                lock(gate)if(privateMediaDownload==operation)privateMediaDownloadStatus=privateMediaDownloadStatus with{State="downloading",Bytes=bytes,Total=total};
            }
            var result=await(service.Kind=="lms"?PrivateMediaControl.LmsDownload(service,link,peer,track,staging,maximum,Allowed,Progress,token):
                PrivateMediaControl.DaapDownload(service,link,peer,track,staging,maximum,Allowed,Progress,token)).ConfigureAwait(false);
            _=PublishPrivateReceivedFile(entry.Root,directory,staging,new(operation.Id,name,result.Bytes,LocalSendProtocol.FileType(name),null),
                result.Hash,null,service.Kind,service.Kind.ToUpperInvariant(),token);
            stage="completed";
        }
        catch(OperationCanceledException){stage="cancelled";issue="Music download has been terminated.";}
        catch(Exception error)when(error is not OutOfMemoryException){issue=TvLibrary.Title(error.Message,180);}
        finally
        {
            try{if(File.Exists(staging))File.Delete(staging);}catch(IOException){}catch(UnauthorizedAccessException){}
            lock(gate)if(privateMediaDownload==operation)
            {
                privateMediaDownloadStatus=privateMediaDownloadStatus with{State=stage,Issue=issue};privateMediaDownload=null;
            }
            operation.Stop.Dispose();
        }
    }
    public bool StopPrivateMediaDownload(PrivateMediaDownloadStop request)
    {
        TvLibrary.Require();if(!request.Confirm)throw new FormatException(I18n.Diagnostic("Confirm to cancel music download.", "49632a13a056"));
        PrivateMediaOperation? operation;lock(gate)operation=privateMediaDownload?.Id==request.Id?privateMediaDownload:null;
        if(operation==null)return false;
        try{operation.Stop.Cancel();return true;}catch(ObjectDisposedException){return false;}
    }
    private async Task FinishPrivateMedia()
    {
        Task? download;lock(gate)download=privateMediaDownload?.Work;
        if(download!=null)await download.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        await privateMediaActions.WaitAsync().ConfigureAwait(false);
        try{lock(gate)privateMediaBrowses.Clear();await CloseSoundBridgeOffer().ConfigureAwait(false);}finally{privateMediaActions.Release();}
    }
}
