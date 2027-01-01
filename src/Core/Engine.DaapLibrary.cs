using System.Net;

namespace MultiTunnelDL.Core;

public sealed partial class Engine
{
    private sealed record DaapDraft(DaapLibraryReview Review,LocalLink Link,IPAddress Receiver,
        DaapLibraryServer.Input[] Inputs,string Profile,string? Ffmpeg);
    private sealed record DaapChangeDraft(DaapLibraryServer Server,DaapLibraryChangeReview Review,DaapLibraryServer.Input[] Add,uint[] Remove);
    private readonly SemaphoreSlim daapLibraryActions=new(1,1);
    private DaapLibraryServer? daapLibrary;

    private static DaapLibraryServer.Input DaapInput(State state,TheaterData library,WindowsShareSelection source,uint id,bool metadata,bool artwork)
    {
        var file=DlnaMediaInput(state,library,source,source.Id,new(),metadata,artwork);
        if(!file.Mime.StartsWith("audio/",StringComparison.Ordinal))
            throw new FormatException(I18n.Diagnostic("For DAAP, select only local audio files.", "c133b21c72af"));
        return new(id,file);
    }
    private static DaapDraft ReviewDaapLibrary(State state,DaapLibraryRequest request)
    {
        TvLibrary.Require();
        if(!NetworkPermits(state.Settings,"https","offer"))throw new IOException(I18n.Diagnostic("Media releases are blocked in the network functions.", "9608a5d42a44"));
        if(!request.AllowPlaintext)throw new FormatException(I18n.Diagnostic("Confirm the unencrypted music release to the selected private counterpart.", "ea507e2c5477"));
        if(!request.DaapEnabled&&!request.RokuLibrary&&!request.MpdEnabled&&!request.SubsonicEnabled&&!request.SlimProtoEnabled)
            throw new FormatException(I18n.Diagnostic("Select at least one music protocol.", "ae8ea0a3b544"));
        if((request.SubsonicChanges||request.SubsonicTranscode||request.SubsonicLyrics)&&!request.SubsonicEnabled)
            throw new FormatException(I18n.Diagnostic("For music changes, audio conversion or lyrics, activate the Subsonic protocol.", "f2f290d7fb43"));
        if((request.SlimProtoTranscode||request.LmsControl)&&!request.SlimProtoEnabled)
            throw new FormatException(I18n.Diagnostic("For SlimProto audio conversion or LMS control, turn on the SlimProto music server.", "508c1dcd3a16"));
        if(request.RokuAudioProfile is not ("original" or "auto" or "wav" or "mp3")||request.RokuCacheMiB is <16 or >512)
            throw new FormatException(I18n.Diagnostic("Check RSP audio format and cache size.", "13414ff7e98a"));
        bool http=request.DaapEnabled||request.RokuLibrary||request.SubsonicEnabled||request.SlimProtoEnabled;
        var ports=new List<int>();
        if(http)ports.Add(request.Port);
        if(request.MpdEnabled)ports.Add(request.MpdPort);
        if(request.SlimProtoEnabled)ports.Add(request.SlimProtoPort);
        if(request.Minutes is <1 or >240||ports.Any(port=>port is <0 or >65535)||
            ports.Where(port=>port!=0).Distinct().Count()!=ports.Count(port=>port!=0))
            throw new FormatException(I18n.Diagnostic("Check release time and separate TCP ports of the music library.", "b2be8cc36a5a"));
        var link=LocalLink.Select(request.Adapter,request.AdapterId);var receiver=link.Peer(request.Receiver);
        if(link.IsIpv6)throw new FormatException(I18n.Diagnostic("The DAAP sharing uses a private IPv4 adapter.", "665cc12e0b66"));
        string name=DlnaLabel(request.Name,"MultiTunnelDL Music Library");
        var selected=ReviewWindowsShare(state,new(request.Items,request.Paths)).Files;
        var theater=request.IncludeMetadata?TheaterCatalog.Snapshot():new TheaterData();
        var inputs=selected.Select((source,index)=>DaapInput(state,theater,source,(uint)(index+1),request.IncludeMetadata,request.IncludeArtwork)).ToArray();
        bool convert=request.RokuLibrary&&request.RokuAudioProfile!="original"||request.SubsonicTranscode||request.SlimProtoTranscode;
        string? ffmpeg=request.IncludeEmbeddedTags||request.SubsonicLyrics||request.MpdEnabled||convert?state.Settings.HlsFfmpegPath:null;
        if((request.MpdEnabled||convert)&&MediaMuxer.LocalExecutable(ffmpeg).Length==0)
            throw new FormatException(I18n.Diagnostic("FFmpeg for music playback or audio conversion in the media settings.", "aa82718cccdf"));
        if(request.SubsonicLyrics&&!MediaMuxer.HasLocalMediaProbe(ffmpeg))
            throw new FormatException(I18n.Diagnostic("Set up FFprobe for embedded lyrics along with FFmpeg in the media settings.", "552f8f4c2ed2"));
        string revision=BroadcastRevision(new{Profile=Storage.Root,Adapter=link.View,Receiver=receiver.ToString(),Name=name,request.Port,
            request.Minutes,request.Discovery,request.RequirePassword,request.AllowPlaintext,request.IncludeMetadata,request.IncludeEmbeddedTags,
            request.IncludeArtwork,request.GroupAlbums,request.GroupArtists,request.RokuLibrary,request.DaapEnabled,
            request.MpdEnabled,request.MpdPort,request.RokuAudioProfile,request.RokuCacheMiB,request.SubsonicEnabled,request.SubsonicChanges,
            request.SubsonicTranscode,request.SlimProtoEnabled,request.SlimProtoPort,request.SlimProtoTranscode,request.LmsControl,
            request.SubsonicLyrics,Ffmpeg=ffmpeg,Files=inputs});
        var review=new DaapLibraryReview(revision,name,link.View.Address,link.View.Id,receiver.ToString(),request.Port,request.Minutes,
            request.Discovery,request.RequirePassword,request.IncludeMetadata,request.IncludeEmbeddedTags,request.IncludeArtwork,
            request.GroupAlbums,request.GroupArtists,inputs.Select(DaapLibraryServer.Describe).ToArray(),request.RokuLibrary,
            request.DaapEnabled,request.MpdEnabled,request.MpdPort,request.RokuAudioProfile,request.RokuCacheMiB,request.SubsonicEnabled,request.SubsonicChanges,
            request.SubsonicTranscode,request.SlimProtoEnabled,request.SlimProtoPort,request.SlimProtoTranscode,request.LmsControl,request.SubsonicLyrics);
        return new(review,link,receiver,inputs,Storage.Root,ffmpeg);
    }
    public DaapLibraryReview PreviewDaapLibrary(DaapLibraryRequest request)
    {lock(gate)return ReviewDaapLibrary(state,request).Review;}
    public static DaapLibraryReview SavedDaapLibraryPreview(DaapLibraryRequest request)=>ReviewDaapLibrary(Storage.Read(),request).Review;
    public DaapLibraryStatus DaapLibraryCurrent()
    {TvLibrary.Require();lock(gate)return daapLibrary?.View()??new();}
    public DaapLibraryCatalog DaapLibraryCatalogCurrent()
    {TvLibrary.Require();lock(gate)return daapLibrary is {Active:true} live?live.PublicCatalog():new(null,0,[],[]);}
    public MpdLibraryQueue MpdLibraryQueueCurrent()
    {
        TvLibrary.Require();DaapLibraryServer? live;
        lock(gate)live=daapLibrary;
        return live is {Active:true}?live.MpdQueue():new(null,0,new(),[]);
    }
    public SlimLibraryQueue SlimLibraryQueueCurrent()
    {
        TvLibrary.Require();DaapLibraryServer? live;lock(gate)live=daapLibrary;
        return live is {Active:true}?live.SlimQueue():new(null,0,new(),[]);
    }
    public Task<SlimLibraryQueue> ApplySlimLibraryAction(SlimLibraryAction request,CancellationToken token)
    {
        if(offlineFixture||!request.Confirm)throw new FormatException(I18n.Diagnostic("Confirm the SlimProto music action.", "1c08a59ebba1"));
        return ActiveMusicLibrary(request.Id).ApplySlim(request,token);
    }
    private DaapLibraryServer ActiveMusicLibrary(string id)
    {
        TvLibrary.Require();
        lock(gate)return daapLibrary is {Active:true} live&&live.Id==id&&NetworkPermits(state.Settings,"https","offer")?
            live:throw new IOException(I18n.Diagnostic("The music library is no longer released.", "dfc6c466903a"));
    }
    public MpdQueueReview PreviewMpdQueueAction(MpdQueueAction request)=>ActiveMusicLibrary(request.Id).ReviewMpd(request);
    public MpdLibraryQueue ApplyMpdQueueAction(MpdQueueAction request)
    {
        if(offlineFixture||!request.Confirm)throw new FormatException(I18n.Diagnostic("Confirm the MPD music action.", "f8d38f2e1608"));
        return ActiveMusicLibrary(request.Id).ApplyMpd(request);
    }
    public DaapLibraryCredential DaapLibraryCredentials(DaapLibraryCredentialRequest request)
    {
        TvLibrary.Require();lock(gate)
        {
            if(!request.Confirm||daapLibrary is not {Active:true} live||live.Id!=request.Id)
                throw new FormatException(I18n.Diagnostic("Confirm the query of the current local DAAP library password.", "1ac4254271a2"));
            return new(live.Id,live.Password,live.SubsonicApiKey);
        }
    }
    public async Task<DaapLibraryStatus> StartDaapLibrary(DaapLibraryRequest request,CancellationToken token)
    {
        if(offlineFixture)throw new IOException(I18n.Diagnostic("DAAP sharing is turned off in offline mode.", "16fe6cf424f2"));
        await daapLibraryActions.WaitAsync(token).ConfigureAwait(false);
        try
        {
            DaapDraft draft;DaapLibraryServer? old;
            lock(gate)
            {
                draft=ReviewDaapLibrary(state,request);
                if(!request.Confirm||request.Revision!=draft.Review.Revision)
                    throw new FormatException(I18n.Diagnostic("Re-check and confirm the selected DAAP library.", "6788f59b727a"));
                if(daapLibrary?.Active==true)throw new IOException(I18n.Diagnostic("A DAAP library has already been released.", "be8f18156933"));
                old=daapLibrary;daapLibrary=null;
            }
            if(old!=null)await old.DisposeAsync().ConfigureAwait(false);
            bool Allowed()=>!LocalUsers.Locked&&Storage.Root==draft.Profile&&!lifetime.IsCancellationRequested&&
                AllowsNetworkAction("https","offer");
            var created=await Task.Run(()=>DaapLibraryServer.Open(draft.Review,draft.Link,draft.Receiver,draft.Inputs,draft.Ffmpeg,
                Allowed,lifetime.Token,token),token).ConfigureAwait(false);
            try
            {
                lock(gate)
                {
                    TvLibrary.Require(draft.Profile);token.ThrowIfCancellationRequested();
                    if(!Allowed())throw new IOException(I18n.Diagnostic("DAAP release has been revoked.", "fe428a47f0ec"));
                    daapLibrary=created;return created.View();
                }
            }
            catch{await created.DisposeAsync().ConfigureAwait(false);throw;}
        }
        finally{daapLibraryActions.Release();}
    }
    private DaapChangeDraft ReviewDaapChange(DaapLibraryChangeRequest request)
    {
        TvLibrary.Require();
        if(daapLibrary is not {Active:true} server||server.Id!=request.Id||!NetworkPermits(state.Settings,"https","offer"))
            throw new IOException(I18n.Diagnostic("The DAAP library is no longer released.", "7884a528784b"));
        var current=server.ReviewCatalog();
        uint[] remove=request.RemoveIds??[];
        if(remove.Length>32||remove.Distinct().Count()!=remove.Length||remove.Any(id=>current.Inputs.All(item=>item.Id!=id)))
            throw new FormatException(I18n.Diagnostic("Select the titles of the current DAAP library to be removed.", "ee2f584655a1"));
        string[] items=request.AddItems??[],paths=request.AddPaths??[];
        if(items.Length+paths.Length==0&&remove.Length==0)throw new FormatException(I18n.Diagnostic("Select title to add or remove.", "4b4153453e5a"));
        WindowsShareSelection[] selected=items.Length+paths.Length==0?[]:ReviewWindowsShare(state,new(items,paths)).Files;
        var theater=current.Review.IncludeMetadata?TheaterCatalog.Snapshot():new TheaterData();
        var additions=selected.Select((file,index)=>DaapInput(state,theater,file,checked(current.NextId+(uint)index),
            current.Review.IncludeMetadata,current.Review.IncludeArtwork)).ToArray();
        var remaining=current.Inputs.Where(item=>!remove.Contains(item.Id)).Concat(additions).ToArray();
        if(remaining.Length>32||remaining.Select(item=>item.File.Path).Distinct(StringComparer.OrdinalIgnoreCase).Count()!=remaining.Length)
            throw new FormatException(I18n.Diagnostic("Share up to 32 different audio files.", "43dd566d2d04"));
        remove=remove.Order().ToArray();
        var added=additions.Select(DaapLibraryServer.Describe).ToArray();
        string revision=BroadcastRevision(new{Profile=Storage.Root,server.Id,current.Revision,Add=additions,Remove=remove});
        var review=new DaapLibraryChangeReview(revision,server.Id,current.Revision,added,remove,
            current.Tracks.Where(item=>!remove.Contains(item.Id)).Concat(added).ToArray());
        return new(server,review,additions,remove);
    }
    public DaapLibraryChangeReview PreviewDaapLibraryChange(DaapLibraryChangeRequest request)
    {lock(gate)return ReviewDaapChange(request).Review;}
    public async Task<DaapLibraryCatalog> ApplyDaapLibraryChange(DaapLibraryChangeRequest request,CancellationToken token)
    {
        if(offlineFixture||!request.Confirm)throw new FormatException(I18n.Diagnostic("Confirm the change of DAAP library.", "1899d241c26c"));
        await daapLibraryActions.WaitAsync(token).ConfigureAwait(false);
        try
        {
            DaapChangeDraft draft;
            lock(gate)
            {
                draft=ReviewDaapChange(request);
                if(draft.Review.Revision!=request.Revision)throw new IOException(I18n.Diagnostic("The DAAP file selection has been changed since the preview.", "7a7494097ce5"));
            }
            return await Task.Run(()=>draft.Server.Change(draft.Review.CatalogRevision,draft.Add,draft.Remove,token),token).ConfigureAwait(false);
        }
        finally{daapLibraryActions.Release();}
    }
    private (DaapLibraryServer Server,DaapPlaylistReview Review) ReviewDaapPlaylist(DaapPlaylistRequest request)
    {
        TvLibrary.Require();
        if(daapLibrary is not {Active:true} server||server.Id!=request.Id||!NetworkPermits(state.Settings,"https","offer"))
            throw new IOException(I18n.Diagnostic("The DAAP library is no longer released.", "7884a528784b"));
        var current=server.ReviewCatalog();
        var existing=request.PlaylistId.HasValue?current.Manual.SingleOrDefault(item=>item.Id==request.PlaylistId.Value):null;
        if(request.PlaylistId.HasValue&&existing==null||request.Remove&&existing==null)
            throw new FormatException(I18n.Diagnostic("Select an editable local DAAP playlist.", "f60aa7982b8e"));
        uint id=existing?.Id??current.NextPlaylist;
        if(existing==null&&(current.Manual.Length>=32||id>=0x7fffffff))
            throw new FormatException(I18n.Diagnostic("The DAAP playlists cannot be extended further.", "3ff58067c8e9"));
        string name=request.Remove?existing!.Name:DlnaLabel(request.Name,"");
        uint[] tracks=request.Remove?existing!.Tracks.ToArray():request.Tracks??existing?.Tracks.ToArray()??[];
        if(name.Length==0||tracks.Length>32||tracks.Distinct().Count()!=tracks.Length||
            tracks.Any(track=>current.Tracks.All(item=>item.Id!=track))||
            !request.Remove&&current.Manual.Any(item=>item.Id!=id&&item.Name.Equals(name,StringComparison.OrdinalIgnoreCase)))
            throw new FormatException(I18n.Diagnostic("Select the unique names and order of released titles.", "3a5e913bf625"));
        string revision=BroadcastRevision(new{Profile=Storage.Root,server.Id,current.Revision,Playlist=id,Name=name,Tracks=tracks,request.Remove});
        return (server,new(revision,server.Id,current.Revision,id,name,tracks.ToArray(),request.Remove));
    }
    public DaapPlaylistReview PreviewDaapPlaylist(DaapPlaylistRequest request)
    {lock(gate)return ReviewDaapPlaylist(request).Review;}
    public async Task<DaapLibraryCatalog> ApplyDaapPlaylist(DaapPlaylistRequest request,CancellationToken token)
    {
        if(offlineFixture||!request.Confirm)throw new FormatException(I18n.Diagnostic("Confirm the DAAP playlist change.", "8667061bd785"));
        await daapLibraryActions.WaitAsync(token).ConfigureAwait(false);
        try
        {
            DaapLibraryServer server;DaapPlaylistReview review;
            lock(gate)
            {
                (server,review)=ReviewDaapPlaylist(request);
                if(review.Revision!=request.Revision)throw new IOException(I18n.Diagnostic("The DAAP playlist has been changed since the preview.", "80491c34969a"));
            }
            token.ThrowIfCancellationRequested();return server.ChangePlaylist(review);
        }
        finally{daapLibraryActions.Release();}
    }
    public async Task<bool> StopDaapLibrary(DaapLibraryStop request,CancellationToken token)
    {
        if(!request.Confirm)throw new FormatException(I18n.Diagnostic("Confirm the stop of the DAAP library.", "a8490fe47c12"));
        await daapLibraryActions.WaitAsync(token).ConfigureAwait(false);
        try
        {
            DaapLibraryServer? live;
            lock(gate)
            {
                TvLibrary.Require();live=daapLibrary;
                if(live?.Id!=request.Id)return false;
                daapLibrary=null;
            }
            await live!.DisposeAsync().ConfigureAwait(false);return true;
        }
        finally{daapLibraryActions.Release();}
    }
    private async Task FinishDaapLibrary()
    {
        await daapLibraryActions.WaitAsync().ConfigureAwait(false);
        try
        {
            DaapLibraryServer? live;lock(gate){live=daapLibrary;daapLibrary=null;}
            if(live!=null)await live.DisposeAsync().ConfigureAwait(false);
        }
        finally{daapLibraryActions.Release();}
    }
}
