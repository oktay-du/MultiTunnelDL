using System.Buffers.Binary;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

namespace MultiTunnelDL.Core;

public sealed record DaapLibraryRequest(string Name,string Adapter,string Receiver,string[]? Items=null,string[]? Paths=null,
    int Port=0,int Minutes=60,bool Discovery=false,bool RequirePassword=true,bool AllowPlaintext=false,
    bool IncludeMetadata=true,bool IncludeEmbeddedTags=false,bool IncludeArtwork=false,bool GroupAlbums=true,bool GroupArtists=false,
    string? AdapterId=null,string? Revision=null,bool Confirm=false,bool RokuLibrary=false,
    bool DaapEnabled=true,bool MpdEnabled=false,int MpdPort=6600,
    string RokuAudioProfile="original",int RokuCacheMiB=128,bool SubsonicEnabled=false,bool SubsonicChanges=false,bool SubsonicTranscode=false,
    bool SlimProtoEnabled=false,int SlimProtoPort=3483,bool SlimProtoTranscode=false,bool LmsControl=false,bool SubsonicLyrics=false);
public sealed record DaapLibraryReview(string Revision,string Name,string Adapter,string AdapterId,string Receiver,int Port,int Minutes,
    bool Discovery,bool RequirePassword,bool IncludeMetadata,bool IncludeEmbeddedTags,bool IncludeArtwork,bool GroupAlbums,bool GroupArtists,DaapLibraryTrack[] Tracks,
    bool RokuLibrary=false,bool DaapEnabled=true,bool MpdEnabled=false,int MpdPort=6600,
    string RokuAudioProfile="original",int RokuCacheMiB=128,bool SubsonicEnabled=false,bool SubsonicChanges=false,bool SubsonicTranscode=false,
    bool SlimProtoEnabled=false,int SlimProtoPort=3483,bool SlimProtoTranscode=false,bool LmsControl=false,bool SubsonicLyrics=false);
public sealed record DaapLibraryStatus(string? Id=null,string State="idle",string? Name=null,string? Adapter=null,string? Receiver=null,
    string? Url=null,int Port=0,DateTimeOffset? Until=null,int Tracks=0,int Playlists=0,int Sessions=0,long Transferred=0,int Requests=0,
    uint Revision=0,string? Discovery=null,bool PasswordRequired=false,bool RokuLibrary=false,int RokuRequests=0,int RokuStreams=0,
    bool EmbeddedTagsRequested=false,int EmbeddedFilesInspected=0,bool DaapEnabled=true,
    string? MpdAddress=null,MpdLibraryStatus? Mpd=null,string RokuAudioProfile="original",
    long RokuCachedBytes=0,int RokuConversions=0,int RokuConversionFailures=0,
    bool SubsonicEnabled=false,int SubsonicRequests=0,int SubsonicStreams=0,bool SubsonicChanges=false,
    bool SubsonicTranscode=false,int SubsonicConversions=0,int SubsonicConversionFailures=0,
    SlimLibraryStatus? SlimProto=null,bool LmsControl=false,bool SubsonicLyrics=false,int SubsonicLyricsTracks=0);
public sealed record DaapLibraryCatalog(string? Id,uint Revision,DaapLibraryTrack[] Tracks,DaapLibraryPlaylist[] Playlists);
public sealed record DaapLibraryChangeRequest(string Id,string[]? AddItems=null,string[]? AddPaths=null,uint[]? RemoveIds=null,
    string? Revision=null,bool Confirm=false);
public sealed record DaapLibraryChangeReview(string Revision,string Id,uint CatalogRevision,DaapLibraryTrack[] Add,uint[] Remove,DaapLibraryTrack[] Result);
public sealed record DaapLibraryStop(string Id,bool Confirm=false);
public sealed record DaapLibraryCredentialRequest(string Id,bool Confirm=false);
public sealed record DaapLibraryCredential(string Id,string? Password,string? SubsonicApiKey=null);
public sealed record DaapPlaylistRequest(string Id,string Name="",uint[]? Tracks=null,uint? PlaylistId=null,bool Remove=false,
    string? Revision=null,bool Confirm=false);
public sealed record DaapPlaylistReview(string Revision,string Id,uint CatalogRevision,uint PlaylistId,string Name,uint[] Tracks,bool Remove);

internal sealed partial class DaapLibraryServer:IAsyncDisposable
{
    internal sealed record Input(uint Id,DlnaLibraryServer.FileInput File);
    private sealed class Asset(Input input,FileStream stream,DaapLibraryTrack track,EmbeddedArtwork? artwork,MediaMuxer.EmbeddedLyric[]? lyrics=null)
    {
        internal Input Input{get;}=input;
        internal FileStream Stream{get;}=stream;
        internal DaapLibraryTrack Track{get;}=track;
        internal EmbeddedArtwork? Artwork{get;}=artwork;
        internal MediaMuxer.EmbeddedLyric[]? Lyrics{get;}=lyrics;
        internal string Tag{get;}="\""+Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16))+"\"";
        private readonly object gate=new();
        private readonly CancellationTokenSource retired=new();
        private int references;
        private bool removing,cancelled,disposed;
        internal Lease? Acquire()
        {
            lock(gate){if(removing)return null;references++;return new(this,retired.Token);}
        }
        internal void Release()
        {
            lock(gate){references--;if(removing&&cancelled&&references==0)Close();}
        }
        internal void Retire()
        {
            lock(gate){if(removing)return;removing=true;}
            try{retired.Cancel();}
            catch(AggregateException){}
            finally{lock(gate){cancelled=true;if(references==0)Close();}}
        }
        private void Close(){if(disposed)return;disposed=true;try{Stream.Dispose();}finally{retired.Dispose();}}
    }
    private sealed class Lease(Asset asset,CancellationToken token):IDisposable
    {
        private int released;
        internal readonly Asset Asset=asset;
        internal readonly CancellationToken Token=token;
        public void Dispose(){if(Interlocked.Exchange(ref released,1)==0)Asset.Release();}
    }
    private sealed record Catalog(Asset[] Assets,DaapLibraryPlaylist[] Playlists,uint Revision,uint NextId,
        DaapLibraryPlaylist[] Manual,uint NextPlaylist);
    private sealed record Request(string Method,string Path,Dictionary<string,string> Query,Dictionary<string,string> Headers,string Raw,
        Dictionary<string,List<string>>? MultiQuery=null)
    {internal bool Head=>Method=="HEAD";}
    private readonly object catalogGate=new(),sessionGate=new(),closeGate=new();
    private readonly DaapLibraryReview review;
    private readonly LocalLink link;
    private readonly IPAddress peer;
    private readonly PrivateTcpPeerListener? listener;
    private readonly MpdLibraryServer? mpd;
    private readonly SlimProtoLibraryServer? slim;
    private readonly RokuAudioCache? rokuAudio;
    private readonly CancellationTokenSource lifetime;
    private readonly Func<bool> allowed;
    private readonly string? ffmpeg;
    private readonly byte[]? password;
    private readonly byte[]? subsonicApiKey;
    private readonly string host,mdnsHost,libraryIdentity;
    private readonly Task serve,guard,advertise;
    private Task? closing;
    private readonly Dictionary<uint,DateTimeOffset> sessions=[];
    private readonly SemaphoreSlim updates=new(2,2);
    private TaskCompletionSource<uint> changed=new(TaskCreationOptions.RunContinuationsAsynchronously);
    private Catalog catalog;
    private bool catalogClosed;
    private long transferred;
    private long nextRouteCheck;
    private int routeAvailable=1;
    private int requests;
    private int rokuRequests,rokuStreams;
    private int rokuConversions,rokuConversionFailures;
    private volatile string discoveryStatus="off";
    internal string Id{get;}=Guid.NewGuid().ToString("N");
    internal DateTimeOffset Until{get;}
    internal bool Active=>!lifetime.IsCancellationRequested&&!serve.IsCompleted;
    internal string? Password
    {
        get{lock(sessionGate)return Active&&password!=null?Encoding.ASCII.GetString(password):null;}
    }
    internal string? SubsonicApiKey
    {
        get{lock(sessionGate)return Active&&subsonicApiKey!=null?Encoding.ASCII.GetString(subsonicApiKey):null;}
    }
    private static byte[] GeneratePassword(int bytes=12)
    {
        byte[] entropy=RandomNumberGenerator.GetBytes(bytes),result=new byte[bytes*2];
        const string hex="0123456789abcdef";
        for(int i=0;i<entropy.Length;i++){result[i*2]=(byte)hex[entropy[i]>>4];result[i*2+1]=(byte)hex[entropy[i]&15];}
        CryptographicOperations.ZeroMemory(entropy);return result;
    }
    private DaapLibraryServer(DaapLibraryReview review,LocalLink link,IPAddress peer,Asset[] assets,string? ffmpeg,
        Func<bool> allowed,CancellationToken owner)
    {
        this.review=review;this.link=link;this.peer=peer;this.ffmpeg=ffmpeg;this.allowed=allowed;
        libraryIdentity=Storage.Root+"\n"+review.Name;
        password=review.RequirePassword?GeneratePassword():null;
        subsonicApiKey=review.RequirePassword&&review.SubsonicEnabled?GeneratePassword(32):null;
        catalog=BuildCatalog(assets,2,assets.Length==0?1:assets.Max(item=>item.Track.Id)+1,[],0x40000000,
            review.GroupAlbums,review.GroupArtists,review.Name);
        lifetime=CancellationTokenSource.CreateLinkedTokenSource(owner);Until=DateTimeOffset.UtcNow.AddMinutes(review.Minutes);
        lifetime.CancelAfter(TimeSpan.FromMinutes(review.Minutes));
        try
        {
            if(review.DaapEnabled||review.RokuLibrary||review.SubsonicEnabled||review.SlimProtoEnabled)listener=new PrivateTcpPeerListener(link,peer,review.Port);
            if(review.RokuLibrary&&review.RokuAudioProfile!="original"||review.SubsonicTranscode||review.SlimProtoTranscode)
            {
                string decoder=MediaMuxer.LocalExecutable(ffmpeg);
                if(decoder.Length==0)throw new IOException(I18n.Diagnostic("FFmpeg for audio conversion.", "64da40081129"));
                rokuAudio=new RokuAudioCache(decoder,Storage.Root,review.RokuCacheMiB);
            }
            if(review.MpdEnabled)
            {
                string decoder=MediaMuxer.LocalExecutable(ffmpeg);
                if(decoder.Length==0)throw new IOException(I18n.Diagnostic("FFmpeg for MPD music playback.", "be16dc201e05"));
                mpd=new MpdLibraryServer(link,peer,review.MpdPort,decoder,password!=null,CheckMpdPassword,
                    PublicCatalog,AcquireMpdTrack,MpdArtwork,Permitted,lifetime.Token);
            }
            if(review.SlimProtoEnabled)
                slim=new SlimProtoLibraryServer(Id,review.Name,link,peer,review.SlimProtoPort,listener!.Port,
                    review.SlimProtoTranscode,review.Discovery,PublicCatalog,Permitted,lifetime.Token);
        }
        catch
        {
            lifetime.Cancel();
            if(listener!=null)listener.DisposeAsync().AsTask().GetAwaiter().GetResult();
            if(mpd!=null)mpd.DisposeAsync().AsTask().GetAwaiter().GetResult();
            if(slim!=null)slim.DisposeAsync().AsTask().GetAwaiter().GetResult();
            rokuAudio?.Dispose();
            if(password!=null)CryptographicOperations.ZeroMemory(password);
            if(subsonicApiKey!=null)CryptographicOperations.ZeroMemory(subsonicApiKey);
            lifetime.Dispose();throw;
        }
        host=link.Address+":"+(listener?.Port??0).ToString(CultureInfo.InvariantCulture);
        mdnsHost="mtdl-"+Id[..12]+".local";
        serve=listener!=null?Serve():ServeMpdOnly();guard=Guard();
        string[] txt=["txtvers=1","Machine Name="+review.Name,"Version=196608","Password="+(password==null?"false":"true"),
            "Database ID="+Persistent("database",1).ToString("X16",CultureInfo.InvariantCulture)];
        txt=txt.Where(item=>Encoding.UTF8.GetByteCount(item)<=255&&!item.Any(char.IsControl)).ToArray();
        var services=new List<LocalServiceMdns.Service>();
        if(review.DaapEnabled)services.Add(new("_daap._tcp.local","MultiTunnelDL-"+Id[..12]+"._daap._tcp.local",listener!.Port,txt));
        if(review.RokuLibrary)services.Add(new("_rsp._tcp.local","MultiTunnelDL-"+Id[..12]+"._rsp._tcp.local",listener!.Port,txt));
        if(mpd!=null)services.Add(new("_mpd._tcp.local","MultiTunnelDL-"+Id[..12]+"._mpd._tcp.local",mpd.Port,[]));
        advertise=review.Discovery&&services.Count>0?LocalServiceMdns.Advertise(link,services.ToArray(),mdnsHost,peer,Permitted,
            value=>discoveryStatus=value,lifetime.Token):Task.CompletedTask;
    }
    internal static async Task<DaapLibraryServer> Open(DaapLibraryReview review,LocalLink link,IPAddress peer,Input[] inputs,string? ffmpeg,
        Func<bool> allowed,CancellationToken owner,CancellationToken token)
    {
        OfflineTestGuard.RequireLive("Private DAAP Music Library");
        var assets=new List<Asset>();
        using var opening=CancellationTokenSource.CreateLinkedTokenSource(owner,token);
        try
        {
            foreach(var input in inputs)
            {
                if(!allowed())throw new IOException(I18n.Diagnostic("DAAP release has been revoked.", "fe428a47f0ec"));
                assets.Add(await OpenAsset(input,review.IncludeEmbeddedTags,review.SubsonicLyrics,ffmpeg,opening.Token).ConfigureAwait(false));
            }
            opening.Token.ThrowIfCancellationRequested();
            if(!allowed())throw new IOException(I18n.Diagnostic("DAAP release has been revoked.", "fe428a47f0ec"));
            return new(review,link,peer,assets.ToArray(),ffmpeg,allowed,owner);
        }
        catch{foreach(var item in assets)item.Retire();throw;}
    }
    private bool CheckMpdPassword(string supplied)
    {
        lock(sessionGate)
        {
            if(lifetime.IsCancellationRequested)return false;
            if(password==null)return true;
            byte[] bytes=Encoding.UTF8.GetBytes(supplied);
            try{return CryptographicOperations.FixedTimeEquals(password,bytes);}
            finally{CryptographicOperations.ZeroMemory(bytes);}
        }
    }
    private MpdPlaybackSource? AcquireMpdTrack(uint id)
    {
        if(!Permitted())return null;
        var lease=FindTrack(id);
        return lease==null?null:new(lease.Asset.Input.File.Path,lease,lease.Token);
    }
    private MpdArtworkSource? MpdArtwork(uint id)
    {
        if(!Permitted())return null;
        var lease=FindTrack(id);
        if(lease?.Asset.Artwork is {} image)return new(image.Bytes,image.Mime,lease,lease.Token);
        lease?.Dispose();return null;
    }
    internal MpdLibraryQueue MpdQueue()=>mpd is {Active:true}?mpd.QueueView(Id):new(null,0,new(),[]);
    internal MpdQueueReview ReviewMpd(MpdQueueAction request)=>
        mpd?.Review(request)??throw new IOException(I18n.Diagnostic("MPD is off for this music library.", "540fe64c6bb5"));
    internal MpdLibraryQueue ApplyMpd(MpdQueueAction request)=>
        mpd?.Apply(request)??throw new IOException(I18n.Diagnostic("MPD is off for this music library.", "540fe64c6bb5"));
    internal SlimLibraryQueue SlimQueue()=>slim is {Active:true}?slim.QueueView():new(null,0,new(),[]);
    internal Task<SlimLibraryQueue> ApplySlim(SlimLibraryAction request,CancellationToken token)=>
        slim?.Apply(request,true,token)??throw new IOException(I18n.Diagnostic("SlimProto is off for this music library.", "116157bba615"));
    internal static DaapLibraryTrack Describe(Input input)
    {
        var file=input.File;var metadata=file.Metadata;
        int? year=metadata?.Date is {Length:>=4} date && int.TryParse(date[..4],out int parsed)&&parsed is >=1 and <=9999?parsed:null;
        return new(input.Id,file.Name,Path.GetExtension(file.Path).TrimStart('.').ToLowerInvariant(),file.Mime,file.Bytes,
            metadata?.Artist,metadata?.Album,null,metadata?.Genre,year,metadata?.DurationMs);
    }
    private static async Task<Asset> OpenAsset(Input input,bool embedded,bool includeLyrics,string? ffmpeg,CancellationToken token)
    {
        var file=input.File;var stream=LocalShareFiles.Open(file.Path,true);
        try
        {
            void Verify()
            {
                if(stream.Length!=file.Bytes||File.GetLastWriteTimeUtc(stream.SafeFileHandle).Ticks!=file.Modified||
                    LocalShareFiles.SampleSha256(stream)!=file.Sample)throw new IOException(I18n.Diagnostic("A selected DAAP file has been modified.", "dbfc39538ba6"));
            }
            Verify();var track=Describe(input);EmbeddedArtwork? artwork=null;MediaMuxer.EmbeddedLyric[]? lyrics=null;
            if(embedded||includeLyrics)
            {
                MediaMuxer.TheaterProbe? probe=null;
                try{probe=await MediaMuxer.InspectTheaterFile(ffmpeg,file.Path,token,includeLyrics).ConfigureAwait(false);}
                catch(Exception error)when(error is IOException or FormatException or UnauthorizedAccessException or System.Text.Json.JsonException){}
                if(probe!=null)
                {
                    if(!probe.Streams.Any(item=>item.Kind=="audio")||probe.Streams.Any(item=>item.Kind=="video"&&!item.AttachedPicture))
                        throw new FormatException(I18n.Diagnostic("DAAP only shares audio files.", "0936e2ab6168"));
                    lyrics=probe.Lyrics;
                    if(embedded)
                    {
                        string? Field(string key,string? fallback=null)=>probe.Tags?.GetValueOrDefault(key)??fallback;
                        int? Number(string key,int? fallback=null)
                        {
                            string value=Field(key)??"";
                            return int.TryParse(value.Split('/')[0],NumberStyles.None,CultureInfo.InvariantCulture,out int parsed)&&parsed is >=1 and <=65535?parsed:fallback;
                        }
                        string date=Field("date")??"";
                        int? year=date.Length>=4&&int.TryParse(date[..4],out int parsed)&&parsed is >=1 and <=9999?parsed:track.Year;
                        var audio=probe.Streams.First(item=>item.Kind=="audio");
                        track=track with{Title=Field("title",track.Title)!,Artist=Field("artist",track.Artist),Album=Field("album",track.Album),
                            AlbumArtist=Field("album_artist"),Genre=Field("genre",track.Genre),Year=year,Track=Number("track"),Disc=Number("disc"),
                            Composer=Field("composer"),Codec=audio.Codec,EmbeddedTagsRead=true,
                            DurationMs=probe.Seconds is >0 and <2147483?checked((int)Math.Round(probe.Seconds.Value*1000)):track.DurationMs,
                            SampleRate=audio.SampleRate,BitrateKbps=(int?)Math.Min(65535,(audio.Bitrate??probe.Bitrate??0)/1000),
                            Channels=audio.Channels,BitDepth=audio.BitDepth,AudioProfile=audio.Profile};
                    }
                }
            }
            if(file.IncludeArtwork)
            {
                try
                {
                    var image=MediaEmbeddedArtwork.Read(file.Path,token);
                    if(image is {Bytes.Length:<=4194304,Mime:"image/jpeg" or "image/png"})
                    {DlnaImageHeader.Validate(image.Bytes,image.Mime);artwork=image;}
                }
                catch(Exception error)when(error is IOException or UnauthorizedAccessException or FormatException){}
            }
            token.ThrowIfCancellationRequested();Verify();
            return new(input,stream,track with{HasArtwork=artwork!=null},artwork,lyrics);
        }
        catch{stream.Dispose();throw;}
    }
    private static Catalog BuildCatalog(Asset[] assets,uint revision,uint nextId,DaapLibraryPlaylist[] manual,uint nextPlaylist,
        bool albums,bool artists,string name)
    {
        var playlists=new List<DaapLibraryPlaylist>{new(1,name,assets.Select(item=>item.Track.Id).ToArray())};
        var used=new HashSet<uint>{1};
        void AddGroups(IEnumerable<IGrouping<string,Asset>> groups,string prefix)
        {
            foreach(var group in groups.OrderBy(item=>item.Key,StringComparer.OrdinalIgnoreCase))
            {
                string label=prefix+group.Key;
                uint id=BinaryPrimitives.ReadUInt32BigEndian(SHA256.HashData(Encoding.UTF8.GetBytes(label)))&0x3fffffff;
                while(id<2||!used.Add(id))id=id==0x3fffffff?2:id+1;
                playlists.Add(new(id,label,group.OrderBy(item=>item.Track.Disc??0).ThenBy(item=>item.Track.Track??0)
                    .ThenBy(item=>item.Track.Title,StringComparer.CurrentCultureIgnoreCase).Select(item=>item.Track.Id).ToArray()));
            }
        }
        if(albums)AddGroups(assets.Where(item=>!string.IsNullOrWhiteSpace(item.Track.Album)).GroupBy(item=>
            string.Join(" · ",new[]{item.Track.AlbumArtist??item.Track.Artist,item.Track.Album}.Where(value=>!string.IsNullOrWhiteSpace(value))),
            StringComparer.OrdinalIgnoreCase),"Album · ");
        if(artists)AddGroups(assets.Where(item=>!string.IsNullOrWhiteSpace(item.Track.Artist)).GroupBy(item=>item.Track.Artist!,StringComparer.OrdinalIgnoreCase),"Interpret · ");
        var existing=assets.Select(item=>item.Track.Id).ToHashSet();
        var retained=manual.Select(item=>item with{Tracks=item.Tracks.Where(existing.Contains).ToArray()}).ToArray();
        playlists.AddRange(retained);
        return new(assets,playlists.ToArray(),revision,nextId,retained,nextPlaylist);
    }
    private Catalog Snapshot(){lock(catalogGate)return catalog;}
    internal DaapLibraryCatalog PublicCatalog()
    {
        var current=Snapshot();return new(Id,current.Revision,current.Assets.Select(item=>item.Track).ToArray(),
            current.Playlists.Select(item=>item with{Tracks=item.Tracks.ToArray()}).ToArray());
    }
    internal (uint Revision,uint NextId,Input[] Inputs,DaapLibraryTrack[] Tracks,DaapLibraryReview Review,
        DaapLibraryPlaylist[] Manual,uint NextPlaylist) ReviewCatalog()
    {
        lock(catalogGate)
        {
            if(catalogClosed)throw new IOException(I18n.Diagnostic("The DAAP library is closed.", "11d739b31a75"));
            return(catalog.Revision,catalog.NextId,catalog.Assets.Select(item=>item.Input).ToArray(),
                catalog.Assets.Select(item=>item.Track).ToArray(),review,catalog.Manual.Select(item=>item with{Tracks=item.Tracks.ToArray()}).ToArray(),catalog.NextPlaylist);
        }
    }
    internal async Task<DaapLibraryCatalog> Change(uint expected,Input[] additions,uint[] removals,CancellationToken token)
    {
        var staged=new List<Asset>();Asset[] retired=[];bool committed=false;
        using var opening=CancellationTokenSource.CreateLinkedTokenSource(token,lifetime.Token);
        try
        {
            foreach(var item in additions)staged.Add(await OpenAsset(item,review.IncludeEmbeddedTags,review.SubsonicLyrics,ffmpeg,opening.Token).ConfigureAwait(false));
            opening.Token.ThrowIfCancellationRequested();if(!Permitted())throw new IOException(I18n.Diagnostic("DAAP release has been revoked.", "fe428a47f0ec"));
            lock(catalogGate)
            {
                if(catalogClosed||catalog.Revision!=expected||lifetime.IsCancellationRequested)
                    throw new IOException(I18n.Diagnostic("The DAAP library has since been changed.", "7031ed33c7e2"));
                retired=catalog.Assets.Where(item=>removals.Contains(item.Track.Id)).ToArray();
                var next=catalog.Assets.Except(retired).Concat(staged).ToArray();
                if(retired.Length!=removals.Length||next.Length>32||next.Select(item=>item.Input.File.Path).Distinct(StringComparer.OrdinalIgnoreCase).Count()!=next.Length)
                    throw new FormatException(I18n.Diagnostic("DAAP file selection is no longer valid.", "27b5239e7809"));
                uint revision=catalog.Revision==uint.MaxValue?2:catalog.Revision+1;
                uint nextId=additions.Length==0?catalog.NextId:checked(additions.Max(item=>item.Id)+1);
                catalog=BuildCatalog(next,revision,nextId,catalog.Manual,catalog.NextPlaylist,review.GroupAlbums,review.GroupArtists,review.Name);committed=true;
                changed.TrySetResult(revision);changed=new(TaskCreationOptions.RunContinuationsAsynchronously);
            }
            foreach(var item in retired)item.Retire();
            rokuAudio?.Invalidate(removals);
            if(review.SubsonicEnabled)SonicPrune();
            mpd?.CatalogChanged();
            slim?.CatalogChanged();
            return PublicCatalog();
        }
        finally{if(!committed)foreach(var item in staged)item.Retire();}
    }
    internal DaapLibraryCatalog ChangePlaylist(DaapPlaylistReview change)
    {
        if(!Permitted())throw new IOException(I18n.Diagnostic("DAAP release has been revoked.", "fe428a47f0ec"));
        lock(catalogGate)
        {
            if(catalogClosed||catalog.Revision!=change.CatalogRevision||change.Id!=Id||lifetime.IsCancellationRequested)
                throw new IOException(I18n.Diagnostic("The DAAP library has since been changed.", "7031ed33c7e2"));
            var manual=catalog.Manual.ToList();
            int index=manual.FindIndex(item=>item.Id==change.PlaylistId);
            uint next=catalog.NextPlaylist;
            if(change.Remove)
            {
                if(index<0)throw new IOException(I18n.Diagnostic("The selected playlist has already been removed.", "28d629ca1118"));
                manual.RemoveAt(index);
            }
            else
            {
                if(change.Tracks.Length>32||change.Tracks.Distinct().Count()!=change.Tracks.Length||
                    change.Tracks.Any(id=>catalog.Assets.All(item=>item.Track.Id!=id))||
                    manual.Where(item=>item.Id!=change.PlaylistId).Any(item=>item.Name.Equals(change.Name,StringComparison.OrdinalIgnoreCase)))
                    throw new FormatException(I18n.Diagnostic("The DAAP playlist contains invalid titles or a duplicate name.", "7ad01d287aca"));
                var entry=new DaapLibraryPlaylist(change.PlaylistId,change.Name,change.Tracks.ToArray(),true);
                if(index>=0)manual[index]=entry;
                else
                {
                    if(manual.Count>=32||change.PlaylistId!=next||next>=0x7fffffff)
                        throw new FormatException(I18n.Diagnostic("The DAAP playlists cannot be extended further.", "3ff58067c8e9"));
                    manual.Add(entry);next++;
                }
            }
            uint revision=catalog.Revision==uint.MaxValue?2:catalog.Revision+1;
            catalog=BuildCatalog(catalog.Assets,revision,catalog.NextId,manual.ToArray(),next,review.GroupAlbums,review.GroupArtists,review.Name);
            changed.TrySetResult(revision);changed=new(TaskCreationOptions.RunContinuationsAsynchronously);
        }
        mpd?.CatalogChanged();
        slim?.CatalogChanged();
        return PublicCatalog();
    }
    internal DaapLibraryStatus View()
    {
        var current=Snapshot();int count;
        lock(sessionGate){ExpireSessions();count=sessions.Count;}
        var mpdStatus=mpd?.View();
        var slimStatus=slim?.View();
        return new(Id,Active?"active":"closed",review.Name,link.View.Address,peer.ToString(),Active&&listener!=null?"http://"+host:null,
            listener?.Port??0,Until,current.Assets.Length,current.Playlists.Length,count,Interlocked.Read(ref transferred),
            Volatile.Read(ref requests),current.Revision,discoveryStatus,password!=null,review.RokuLibrary,
            Volatile.Read(ref rokuRequests),Volatile.Read(ref rokuStreams),review.IncludeEmbeddedTags,
            current.Assets.Count(item=>item.Track.EmbeddedTagsRead),review.DaapEnabled,
            Active&&mpd?.Active==true?link.Address+":"+mpd.Port.ToString(CultureInfo.InvariantCulture):null,mpdStatus,
            review.RokuAudioProfile,rokuAudio?.CachedSize??0,Volatile.Read(ref rokuConversions),Volatile.Read(ref rokuConversionFailures),
            review.SubsonicEnabled,Volatile.Read(ref subsonicRequests),Volatile.Read(ref subsonicStreams),review.SubsonicChanges,
            review.SubsonicTranscode,Volatile.Read(ref subsonicConversions),Volatile.Read(ref subsonicConversionFailures),slimStatus,review.LmsControl,
            review.SubsonicLyrics,current.Assets.Count(item=>item.Lyrics!=null));
    }
    private bool Permitted()
    {
        if(lifetime.IsCancellationRequested)return false;
        try
        {
            if(!allowed())return false;
            long now=Environment.TickCount64,due=Interlocked.Read(ref nextRouteCheck);
            if(now>=due&&Interlocked.CompareExchange(ref nextRouteCheck,now+750,due)==due)
                Volatile.Write(ref routeAvailable,link.Available()?1:0);
            return Volatile.Read(ref routeAvailable)!=0;
        }
        catch(Exception error)when(error is IOException or FormatException or UnauthorizedAccessException or InvalidOperationException){return false;}
    }
    private async Task Guard()
    {
        try{while(Permitted())await Task.Delay(1000,lifetime.Token).ConfigureAwait(false);}
        catch(OperationCanceledException){}
        finally{if(!lifetime.IsCancellationRequested)await lifetime.CancelAsync().ConfigureAwait(false);}
    }
    private async Task Serve()
    {
        var token=lifetime.Token;var clients=new List<Task>();
        try
        {
            while(Permitted())
            {
                foreach(var task in clients.Where(item=>item.IsCompleted).ToArray())
                {clients.Remove(task);await task.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);}
                if(clients.Count>=8){await Task.WhenAny(clients).WaitAsync(token).ConfigureAwait(false);continue;}
                var connection=await listener!.Accept(token).ConfigureAwait(false);
                if(!Permitted()){connection.Dispose();break;}
                clients.Add(Handle(connection,token));
            }
        }
        catch(Exception error)when(error is IOException or SocketException or OperationCanceledException or ObjectDisposedException){}
        finally
        {
            await lifetime.CancelAsync().ConfigureAwait(false);await listener!.DisposeAsync().ConfigureAwait(false);
            await Task.WhenAll(clients).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            rokuAudio?.Dispose();
            try{CloseCatalog();}
            finally
            {
                lock(sessionGate)
                {
                    sessions.Clear();if(password!=null)CryptographicOperations.ZeroMemory(password);
                    if(subsonicApiKey!=null)CryptographicOperations.ZeroMemory(subsonicApiKey);
                }
            }
        }
    }
    private async Task ServeMpdOnly()
    {
        try{await mpd!.Completion.ConfigureAwait(false);}
        finally
        {
            await lifetime.CancelAsync().ConfigureAwait(false);
            CloseCatalog();
            lock(sessionGate){if(password!=null)CryptographicOperations.ZeroMemory(password);}
        }
    }
    private void CloseCatalog()
    {
        Asset[] previous;
        lock(catalogGate){if(catalogClosed)return;catalogClosed=true;previous=catalog.Assets;changed.TrySetCanceled();}
        foreach(var item in previous)item.Retire();
    }
    private ulong Persistent(string kind,uint id)=>Persistent(kind,id.ToString(CultureInfo.InvariantCulture));
    private ulong Persistent(string kind,string value)=>BinaryPrimitives.ReadUInt64BigEndian(SHA256.HashData(
        Encoding.UTF8.GetBytes(libraryIdentity+"\n"+kind+"\n"+value)));
    private ulong PersistentTrack(Catalog current,uint id)
    {
        var file=current.Assets.Single(item=>item.Track.Id==id).Input.File;
        return Persistent("track",file.Id+"\n"+file.Sample);
    }
    private ulong PersistentPlaylist(Catalog current,uint id)
    {
        if(id==1)return Persistent("playlist",1);
        var playlist=current.Playlists.Single(item=>item.Id==id);
        return playlist.Manual?Persistent("manual playlist",Id+"/"+id.ToString(CultureInfo.InvariantCulture)):
            Persistent("playlist",playlist.Name);
    }
    private void ExpireSessions()
    {
        var now=DateTimeOffset.UtcNow;
        foreach(var id in sessions.Where(item=>item.Value<=now).Select(item=>item.Key).ToArray())sessions.Remove(id);
    }
    private uint Login()
    {
        lock(sessionGate)
        {
            ExpireSessions();if(sessions.Count>=16)return 0;
            uint id;do{id=(uint)RandomNumberGenerator.GetInt32(1,int.MaxValue);}while(sessions.ContainsKey(id));
            sessions[id]=DateTimeOffset.UtcNow.AddMinutes(30);return id;
        }
    }
    private bool Session(uint id)
    {
        lock(sessionGate)
        {
            ExpireSessions();if(!sessions.ContainsKey(id))return false;
            sessions[id]=DateTimeOffset.UtcNow.AddMinutes(30);return true;
        }
    }
    private bool Authenticate(Request request)
    {
        if(password==null)return true;
        if(!request.Headers.TryGetValue("Authorization",out string? value)||!value.StartsWith("Basic ",StringComparison.OrdinalIgnoreCase)||value.Length>1024)return false;
        byte[] decoded;
        try{decoded=Convert.FromBase64String(value[6..]);}
        catch(FormatException){return false;}
        try
        {
            int delimiter=Array.IndexOf(decoded,(byte)':');
            return delimiter>=0&&CryptographicOperations.FixedTimeEquals(decoded.AsSpan(delimiter+1),password);
        }
        finally{CryptographicOperations.ZeroMemory(decoded);}
    }
    private Request Parse(string raw)
    {
        string[] lines=raw.Split("\r\n",StringSplitOptions.None);
        string[] first=lines[0].Split(' ',StringSplitOptions.None);
        if(first is not [("GET" or "HEAD" or "POST"),var target,("HTTP/1.1" or "HTTP/1.0")]||target.Length>8192||
            !target.StartsWith('/')||target.StartsWith("//",StringComparison.Ordinal)||target.Any(char.IsControl)||target.Contains('#')||target.Contains('\\'))
            throw new FormatException(I18n.Diagnostic("Invalid DAAP request.", "0bb1fae14f76"));
        var headers=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        foreach(string line in lines.Skip(1).TakeWhile(line=>line.Length>0))
        {
            int colon=line.IndexOf(':');
            if(colon<=0||!headers.TryAdd(line[..colon].Trim(),line[(colon+1)..].Trim()))throw new FormatException(I18n.Diagnostic("Invalid DAAP header.", "7afc0522a39f"));
        }
        if(headers.TryGetValue("Host",out var actual))
        {
            int port=listener?.Port??throw new InvalidOperationException(I18n.Diagnostic("No HTTP endpoint for the media library active.", "0de6fe07e273"));
            string dns=mdnsHost+":"+port.ToString(CultureInfo.InvariantCulture);
            if(!actual.Equals(host,StringComparison.OrdinalIgnoreCase)&&!actual.Equals(dns,StringComparison.OrdinalIgnoreCase)&&
                !((port is 80 or 3689)&&(actual.Equals(link.View.Address,StringComparison.OrdinalIgnoreCase)||actual.Equals(mdnsHost,StringComparison.OrdinalIgnoreCase))))
                throw new FormatException(I18n.Diagnostic("Invalid DAAP endpoint.", "de30bf70f0b8"));
        }
        else if(first[2]=="HTTP/1.1")throw new FormatException(I18n.Diagnostic("DAAP host is missing.", "71d54d2056b2"));
        int question=target.IndexOf('?');string path=question<0?target:target[..question];
        if(path.Any(character=>!(char.IsAsciiLetterOrDigit(character)||character is '/' or '-' or '_' or '.')))
            throw new FormatException(I18n.Diagnostic("Invalid DAAP path.", "eac28678b0ff"));
        var query=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        Dictionary<string,List<string>>? multi=path.StartsWith("/rest/",StringComparison.Ordinal)?new(StringComparer.OrdinalIgnoreCase):null;
        bool post=first[0]=="POST";
        if(headers.ContainsKey("Transfer-Encoding")||headers.ContainsKey("Content-Encoding")||
            !post&&headers.TryGetValue("Content-Length",out var size)&&size!="0")throw new FormatException(I18n.Diagnostic("Music Server request contains unexpected data.", "7e0dc7d25be2"));
        if(post)
        {
            bool json=path is "/jsonrpc.js" or "/rest/getTranscodeDecision" or "/rest/getTranscodeDecision.view";
            if(multi==null&&!json||!headers.TryGetValue("Content-Length",out var length)||
                !int.TryParse(length,NumberStyles.None,CultureInfo.InvariantCulture,out int count)||count>65536||
                !System.Net.Http.Headers.MediaTypeHeaderValue.TryParse(headers.GetValueOrDefault("Content-Type"),out var type)||
                !string.Equals(type.MediaType,json?"application/json":"application/x-www-form-urlencoded",StringComparison.OrdinalIgnoreCase)||
                type.CharSet!=null&&!type.CharSet.Trim('"').Equals("utf-8",StringComparison.OrdinalIgnoreCase))
                throw new FormatException(I18n.Diagnostic("Invalid Subsonic Form Request.", "240d643f624b"));
            if(headers.TryGetValue("Expect",out string? expect)&&!expect.Equals("100-continue",StringComparison.OrdinalIgnoreCase))
                throw new FormatException(I18n.Diagnostic("Unsupported Subsonic request expectation.", "c1b20bb7d025"));
        }
        var request=new Request(first[0],path,query,headers,raw,multi);
        if(question>=0)ParseParameters(request,target[(question+1)..]);
        return request;
    }
    private static void ParseParameters(Request request,string encoded)
    {
        var query=request.Query;var multi=request.MultiQuery;
        int queryCount=multi==null?query.Count:multi.Values.Sum(values=>values.Count);
        foreach(var part in encoded.Split('&',StringSplitOptions.RemoveEmptyEntries))
        {
            int equals=part.IndexOf('=');
            if(equals<=0||++queryCount>(multi==null?32:512))throw new FormatException(I18n.Diagnostic("Invalid Music Server parameters.", "70b0f8464307"));
            string key=multi==null?Uri.UnescapeDataString(part[..equals]):SonicFormValue(part[..equals]);
            string value=multi==null?Uri.UnescapeDataString(part[(equals+1)..]):SonicFormValue(part[(equals+1)..]);
            if(key.Length>80||value.Length>4096||key.Any(char.IsControl)||value.Any(char.IsControl))
                throw new FormatException(I18n.Diagnostic("Invalid Music Server parameters.", "70b0f8464307"));
            if(!query.TryAdd(key,value)&&(multi==null||key is not ("id" or "albumId" or "artistId" or "songId" or "songIdToAdd" or "songIndexToRemove" or "time")))
                throw new FormatException(I18n.Diagnostic("Duplicate request parameter.", "a9ecce8df207"));
            if(multi!=null)
            {
                if(!multi.TryGetValue(key,out var values))multi[key]=values=[];
                if(values.Count>=256)throw new FormatException(I18n.Diagnostic("Too many request values.", "0937b00fccee"));
                values.Add(value);
            }
        }
    }
    private static string SonicFormValue(string encoded)
    {
        // Reject malformed escapes and invalid UTF-8 instead of interpreting
        // ambiguous credentials or silently changing library search strings.
        byte[] raw=Encoding.UTF8.GetBytes(encoded);int count=0;
        try
        {
            for(int i=0;i<raw.Length;i++)
            {
                byte value=raw[i];
                if(value==(byte)'+')raw[count++]=(byte)' ';
                else if(value==(byte)'%')
                {
                    if(i+2>=raw.Length||!byte.TryParse(Encoding.ASCII.GetString(raw,i+1,2),NumberStyles.AllowHexSpecifier,
                        CultureInfo.InvariantCulture,out byte decoded))throw new FormatException(I18n.Diagnostic("Invalid Subsonic Form Coding.", "7820866efeed"));
                    raw[count++]=decoded;i+=2;
                }
                else raw[count++]=value;
            }
            return new UTF8Encoding(false,true).GetString(raw,0,count);
        }
        catch(DecoderFallbackException error){throw new FormatException(I18n.Diagnostic("Invalid Subsonic UTF-8 coding.", "f3d2c2e98e5d"),error);}
        finally{CryptographicOperations.ZeroMemory(raw);}
    }
    private async Task ReadSonicForm(Stream network,Request request,CancellationToken token)
    {
        if(request.Method!="POST"||!request.Path.StartsWith("/rest/",StringComparison.Ordinal))return;
        if(request.Path is "/rest/getTranscodeDecision" or "/rest/getTranscodeDecision.view")return;
        if(!review.SubsonicEnabled||!Permitted())throw new FormatException(I18n.Diagnostic("Subsonic is not released.", "03dd32c005bf"));
        int length=int.Parse(request.Headers["Content-Length"],CultureInfo.InvariantCulture);
        if(length==0)return;
        if(request.Headers.ContainsKey("Expect"))
            await network.WriteAsync("HTTP/1.1 100 Continue\r\n\r\n"u8.ToArray(),token).ConfigureAwait(false);
        byte[] body=new byte[length];
        try
        {
            await network.ReadExactlyAsync(body,token).ConfigureAwait(false);
            if(!Permitted())throw new OperationCanceledException(token);
            ParseParameters(request,new UTF8Encoding(false,true).GetString(body));
        }
        catch(DecoderFallbackException error){throw new FormatException(I18n.Diagnostic("Invalid Subsonic Form Coding.", "7820866efeed"),error);}
        finally{CryptographicOperations.ZeroMemory(body);}
    }
    private async Task Handle(Stream connection,CancellationToken token)
    {
        using(connection)
        using(var idle=CancellationTokenSource.CreateLinkedTokenSource(token))
        {
            idle.CancelAfter(TimeSpan.FromSeconds(12));
            try
            {
                var first=new byte[1];await connection.ReadExactlyAsync(first,idle.Token).ConfigureAwait(false);
                Request request;
                try
                {
                    request=Parse(await AppGateway.ReadHeader(connection,first[0],idle.Token).ConfigureAwait(false));
                    await ReadSonicForm(connection,request,idle.Token).ConfigureAwait(false);
                }
                catch(FormatException){await Reply(connection,"400 Bad Request",[],false,idle.Token).ConfigureAwait(false);return;}
                if(!Permitted())return;
                Interlocked.Increment(ref requests);
                if(request.Path.StartsWith("/slim/",StringComparison.Ordinal))
                {
                    await HandleSlimStream(connection,request,idle).ConfigureAwait(false);return;
                }
                if(request.Path=="/jsonrpc.js"||request.Path.StartsWith("/music/",StringComparison.Ordinal))
                {
                    await HandleLmsHttp(connection,request,idle).ConfigureAwait(false);return;
                }
                if(request.Path.StartsWith("/rest/",StringComparison.Ordinal))
                {
                    if(review.SubsonicEnabled)await HandleSubsonic(connection,request,idle).ConfigureAwait(false);
                    else await Reply(connection,"404 Not Found",[],request.Head,idle.Token).ConfigureAwait(false);
                    return;
                }
                if(request.Path.StartsWith("/rsp/",StringComparison.Ordinal))
                {
                    if(review.RokuLibrary)await HandleRoku(connection,request,idle).ConfigureAwait(false);
                    else await Reply(connection,"404 Not Found",[],request.Head,idle.Token).ConfigureAwait(false);
                    return;
                }
                if(!review.DaapEnabled)
                {await Reply(connection,"404 Not Found",[],request.Head,idle.Token).ConfigureAwait(false);return;}
                if(request.Path=="/server-info")
                {await Reply(connection,"200 OK",DaapLibraryDocuments.ServerInfo(review.Name,password!=null,request.Headers.GetValueOrDefault("Client-DAAP-Version")),request.Head,idle.Token).ConfigureAwait(false);return;}
                if(request.Path=="/content-codes")
                {await Reply(connection,"200 OK",DaapLibraryDocuments.ContentCodes(),request.Head,idle.Token).ConfigureAwait(false);return;}
                if(request.Path=="/login"&&!request.Head)
                {
                    if(!Authenticate(request))
                    {await Reply(connection,"401 Unauthorized",[],false,idle.Token,extra:"WWW-Authenticate: Basic realm=\"MultiTunnelDL\"\r\n").ConfigureAwait(false);return;}
                    uint session=Login();
                    await Reply(connection,session==0?"503 Service Unavailable":"200 OK",session==0?[]:DaapLibraryDocuments.Login(session),false,idle.Token).ConfigureAwait(false);
                    return;
                }
                if(!uint.TryParse(request.Query.GetValueOrDefault("session-id"),NumberStyles.None,CultureInfo.InvariantCulture,out uint id)||!Session(id))
                {await Reply(connection,"403 Forbidden",[],request.Head,idle.Token).ConfigureAwait(false);return;}
                if(request.Path=="/logout"&&!request.Head)
                {
                    lock(sessionGate)sessions.Remove(id);
                    await Reply(connection,"204 No Content",[],false,idle.Token).ConfigureAwait(false);return;
                }
                if(request.Path=="/update")
                {
                    idle.CancelAfter(TimeSpan.FromSeconds(25));
                    uint revision=await WaitRevision(request.Query.GetValueOrDefault("revision-number"),request.Head,idle.Token).ConfigureAwait(false);
                    if(Permitted()&&Session(id))await Reply(connection,"200 OK",DaapLibraryDocuments.Update(revision),request.Head,idle.Token).ConfigureAwait(false);
                    return;
                }
                var current=Snapshot();byte[]? body=null;
                try
                {
                    if(request.Path=="/databases")body=DaapLibraryDocuments.Databases(review.Name,current.Assets.Length,current.Playlists.Length,Persistent("database",1));
                    else if(request.Path=="/databases/1/containers")body=DaapLibraryDocuments.Playlists(current.Playlists,value=>PersistentPlaylist(current,value));
                    else if(request.Path.StartsWith("/databases/1/browse/",StringComparison.Ordinal))
                        body=DaapLibraryDocuments.Browse(current.Assets.Select(item=>item.Track).ToArray(),request.Path["/databases/1/browse/".Length..],
                            request.Query.GetValueOrDefault("query"),request.Query.GetValueOrDefault("index"));
                    else if(request.Path=="/databases/1/items"||request.Path.StartsWith("/databases/1/containers/",StringComparison.Ordinal)&&request.Path.EndsWith("/items",StringComparison.Ordinal))
                    {
                        bool playlist=request.Path!="/databases/1/items";
                        var tracks=current.Assets.Select(item=>item.Track).ToArray();
                        if(playlist)
                        {
                            var parts=request.Path.Split('/');
                            if(parts.Length!=6||!uint.TryParse(parts[4],NumberStyles.None,CultureInfo.InvariantCulture,out uint playlistId))
                                throw new FormatException(I18n.Diagnostic("Invalid DAAP playlist.", "9a7c6b3686df"));
                            var found=current.Playlists.FirstOrDefault(item=>item.Id==playlistId);
                            if(found==null){await Reply(connection,"404 Not Found",[],request.Head,idle.Token).ConfigureAwait(false);return;}
                            tracks=found.Tracks.Select(track=>tracks.Single(item=>item.Id==track)).ToArray();
                        }
                        body=DaapLibraryDocuments.Tracks(tracks,playlist,request.Query.GetValueOrDefault("query"),request.Query.GetValueOrDefault("index"),
                            request.Query.GetValueOrDefault("meta"),value=>PersistentTrack(current,value));
                    }
                }
                catch(FormatException){await Reply(connection,"400 Bad Request",[],request.Head,idle.Token).ConfigureAwait(false);return;}
                if(body!=null)
                {
                    if(Permitted()&&Session(id))await Reply(connection,"200 OK",body,request.Head,idle.Token).ConfigureAwait(false);
                    return;
                }
                if(await SendTrack(connection,request,()=>Permitted()&&Session(id),idle).ConfigureAwait(false))return;
                await Reply(connection,"404 Not Found",[],request.Head,idle.Token).ConfigureAwait(false);
            }
            catch(Exception error)when(error is IOException or SocketException or OperationCanceledException or ObjectDisposedException or FormatException){}
        }
    }
    private async Task<uint> WaitRevision(string? requested,bool head,CancellationToken token)
    {
        Task<uint>? pending=null;uint revision;
        lock(catalogGate)
        {
            revision=catalog.Revision;
            if(!head&&uint.TryParse(requested,NumberStyles.None,CultureInfo.InvariantCulture,out uint old)&&old==revision&&!catalogClosed)
                pending=changed.Task;
        }
        if(pending==null||!await updates.WaitAsync(0,token).ConfigureAwait(false))return revision;
        try
        {
            try{return await pending.WaitAsync(TimeSpan.FromSeconds(18),token).ConfigureAwait(false);}
            catch(TimeoutException){return Snapshot().Revision;}
        }
        finally{updates.Release();}
    }
    private Lease? FindTrack(uint id)
    {
        lock(catalogGate)return catalogClosed?null:catalog.Assets.FirstOrDefault(item=>item.Track.Id==id)?.Acquire();
    }
    private async Task<bool> SendTrack(Stream network,Request request,Func<bool> authorized,CancellationTokenSource idle)
    {
        string[] path=request.Path.Split('/');
        if(path.Length<5||path[1]!="databases"||path[2]!="1"||path[3]!="items")return false;
        bool artwork=path.Length==7&&path[5]=="extra_data"&&path[6]=="artwork";
        string[] track=path[4].Split('.');
        if(!artwork&&(path.Length!=5||track.Length!=2)||artwork&&track.Length!=1||
            !uint.TryParse(track[0],NumberStyles.None,CultureInfo.InvariantCulture,out uint id))return false;
        using var lease=FindTrack(id);if(lease==null)return false;
        var asset=lease.Asset;
        using var stop=CancellationTokenSource.CreateLinkedTokenSource(idle.Token,lease.Token);
        var token=stop.Token;
        if(artwork)
        {
            if(asset.Artwork is not {} image)return false;
            if(authorized())
            {
                await Reply(network,"200 OK",image.Bytes,request.Head,token,image.Mime).ConfigureAwait(false);
                if(!request.Head)Interlocked.Add(ref transferred,image.Bytes.Length);
            }
            return true;
        }
        if(track[1]!=asset.Track.Format)return false;
        var bytes=TorShareSession.SelectBytes(request.Raw,asset.Track.Bytes,asset.Tag,request.Head);
        string status=bytes.Unsatisfiable?"416 Range Not Satisfiable":bytes.Partial?"206 Partial Content":"200 OK";
        string range=bytes.Unsatisfiable?FormattableString.Invariant($"Content-Range: bytes */{asset.Track.Bytes}\r\n"):
            bytes.Partial?FormattableString.Invariant($"Content-Range: bytes {bytes.Offset}-{bytes.Offset+bytes.Length-1}/{asset.Track.Bytes}\r\n"):"";
        if(!authorized())return true;
        await Header(network,status,asset.Track.Mime,bytes.Length,token,"Accept-Ranges: bytes\r\nETag: "+asset.Tag+"\r\n"+range).ConfigureAwait(false);
        if(request.Head||bytes.Unsatisfiable)return true;
        byte[] buffer=new byte[65536];long sent=0;
        while(sent<bytes.Length&&authorized())
        {
            idle.CancelAfter(TimeSpan.FromSeconds(25));
            int count=await RandomAccess.ReadAsync(asset.Stream.SafeFileHandle,buffer.AsMemory(0,(int)Math.Min(buffer.Length,bytes.Length-sent)),
                bytes.Offset+sent,token).ConfigureAwait(false);
            if(count==0)throw new EndOfStreamException();
            if(!authorized())return true;
            await network.WriteAsync(buffer.AsMemory(0,count),token).ConfigureAwait(false);
            sent+=count;Interlocked.Add(ref transferred,count);
        }
        return true;
    }
    private async Task HandleRoku(Stream network,Request request,CancellationTokenSource idle)
    {
        Interlocked.Increment(ref rokuRequests);
        if(!Authenticate(request))
        {
            await Reply(network,"401 Unauthorized",[],request.Head,idle.Token,extra:"WWW-Authenticate: Basic realm=\"MultiTunnelDL\"\r\n").ConfigureAwait(false);
            return;
        }
        var current=Snapshot();byte[]? body=null;
        try
        {
            var codecs=RokuAudioTranscode.Accept(request.Headers.GetValueOrDefault("Accept-Codecs"));
            string[] path=request.Path.Split('/');
            if(request.Path=="/rsp/info")body=RokuLibraryDocuments.Info(review.Name,current.Assets.Length);
            else if(request.Path=="/rsp/db")body=RokuLibraryDocuments.Databases(current.Playlists);
            else if((path.Length is 4 or 5)&&path[1]=="rsp"&&path[2]=="db"&&uint.TryParse(path[3],NumberStyles.None,CultureInfo.InvariantCulture,out uint listId))
            {
                var tracks=current.Assets.Select(item=>item.Track).ToArray();
                if(listId!=0)
                {
                    var playlist=current.Playlists.SingleOrDefault(item=>item.Id==listId);
                    if(playlist==null)throw new FormatException(I18n.Diagnostic("RSP playlist missing.", "03386c46f4d6"));
                    tracks=playlist.Tracks.Select(id=>tracks.Single(item=>item.Id==id)).ToArray();
                }
                string? query=request.Query.GetValueOrDefault("query"),offset=request.Query.GetValueOrDefault("offset"),limit=request.Query.GetValueOrDefault("limit");
                body=path.Length==5?RokuLibraryDocuments.Browse(tracks,path[4],query,offset,limit):
                    RokuLibraryDocuments.Items(tracks,query,offset,limit,request.Query.GetValueOrDefault("type"),
                        track=>RokuRepresentation(current,track,codecs));
            }
            else if(path.Length==4&&path[1]=="rsp"&&path[2]=="stream"&&uint.TryParse(path[3],NumberStyles.None,CultureInfo.InvariantCulture,out uint trackId))
            {
                var track=current.Assets.FirstOrDefault(item=>item.Track.Id==trackId)?.Track;
                if(track!=null)
                {
                    if(!request.Head)Interlocked.Increment(ref rokuStreams);
                    try
                    {
                        string format=RokuAudioTranscode.Choose(track,review.RokuAudioProfile,codecs,review.RokuCacheMiB);
                        if(format=="unavailable")
                        {await Reply(network,"415 Unsupported Media Type",[],request.Head,idle.Token).ConfigureAwait(false);return;}
                        if(format!="original"&&rokuAudio!=null)
                        {
                            if(await SendRokuConverted(network,request,trackId,format,idle).ConfigureAwait(false))return;
                        }
                        else
                        if(await SendTrack(network,request with{Path="/databases/1/items/"+trackId.ToString(CultureInfo.InvariantCulture)+"."+track.Format},
                            Permitted,idle).ConfigureAwait(false))return;
                    }
                    finally{if(!request.Head)Interlocked.Decrement(ref rokuStreams);}
                }
                await Reply(network,"404 Not Found",[],request.Head,idle.Token).ConfigureAwait(false);return;
            }
            body??=RokuLibraryDocuments.Error("Unknown RSP request.");
        }
        catch(Exception error)when(error is FormatException or System.Text.RegularExpressions.RegexMatchTimeoutException)
        {body=RokuLibraryDocuments.Error("RSP catalogue request is invalid.");}
        if(Permitted())await Reply(network,"200 OK",body,request.Head,idle.Token,"text/xml; charset=utf-8").ConfigureAwait(false);
    }
    private RokuAudioRepresentation RokuRepresentation(Catalog current,DaapLibraryTrack track,HashSet<string> codecs)
    {
        string format=RokuAudioTranscode.Choose(track,review.RokuAudioProfile,codecs,review.RokuCacheMiB);
        if(format=="original")return new(track);
        if(format=="unavailable")return new(track,Disabled:true);
        var asset=current.Assets.First(item=>item.Track.Id==track.Id);
        long exact=rokuAudio?.CachedBytes(track.Id,asset.Tag,format)??0;
        return new(RokuAudioTranscode.Describe(track,format,exact),RokuAudioTranscode.NativeCodec(track));
    }
    private async Task<bool> SendRokuConverted(Stream network,Request request,uint id,string format,CancellationTokenSource idle,
        int bitrate=RokuAudioTranscode.Mp3Kbps,int startSeconds=0,bool subsonic=false,Func<bool>? authorize=null,bool rawErrors=false)
    {
        bool Authorized()=>Permitted()&&(authorize==null||authorize());
        using var source=FindTrack(id);if(source==null)return false;
        var asset=source.Asset;
        using var stop=CancellationTokenSource.CreateLinkedTokenSource(idle.Token,source.Token);
        var token=stop.Token;
        idle.CancelAfter(TimeSpan.FromMinutes(3));
        RokuAudioCache.Lease converted;
        try
        {
            converted=await rokuAudio!.Acquire(id,asset.Tag,asset.Input.File.Path,format,Authorized,token,bitrate,startSeconds).ConfigureAwait(false);
            if(converted.Created)
            {
                if(subsonic)Interlocked.Increment(ref subsonicConversions);else if(authorize==null)Interlocked.Increment(ref rokuConversions);
            }
        }
        catch(RokuAudioCache.BusyException)
        {
            if(Authorized())
            {
                if(subsonic&&!rawErrors)await SonicReply(network,request,token,error:new(0,"Audio conversion is busy")).ConfigureAwait(false);
                else await Reply(network,"503 Service Unavailable",[],request.Head,token,extra:"Retry-After: 2\r\n").ConfigureAwait(false);
            }
            return true;
        }
        catch(Exception error)when(error is IOException or UnauthorizedAccessException or FormatException or System.ComponentModel.Win32Exception)
        {
            if(subsonic)Interlocked.Increment(ref subsonicConversionFailures);else if(authorize==null)Interlocked.Increment(ref rokuConversionFailures);
            if(Authorized()&&!token.IsCancellationRequested)
            {
                if(subsonic&&!rawErrors)await SonicReply(network,request,token,error:new(0,"Audio conversion unavailable")).ConfigureAwait(false);
                else await Reply(network,"503 Service Unavailable",[],request.Head,token).ConfigureAwait(false);
            }
            return true;
        }
        using(converted)
        {
            var selection=TorShareSession.SelectBytes(request.Raw,converted.Bytes,converted.Tag,request.Head);
            string status=selection.Unsatisfiable?"416 Range Not Satisfiable":selection.Partial?"206 Partial Content":"200 OK";
            string range=selection.Unsatisfiable?FormattableString.Invariant($"Content-Range: bytes */{converted.Bytes}\r\n"):
                selection.Partial?FormattableString.Invariant($"Content-Range: bytes {selection.Offset}-{selection.Offset+selection.Length-1}/{converted.Bytes}\r\n"):"";
            idle.CancelAfter(TimeSpan.FromSeconds(25));
            if(!Authorized())return true;
            await Header(network,status,RokuAudioTranscode.Mime(format),selection.Length,token,
                "Accept-Ranges: bytes\r\nETag: "+converted.Tag+"\r\n"+range).ConfigureAwait(false);
            if(request.Head||selection.Unsatisfiable)return true;
            byte[] buffer=new byte[65536];long sent=0;
            while(sent<selection.Length&&Authorized())
            {
                idle.CancelAfter(TimeSpan.FromSeconds(25));
                int count=await RandomAccess.ReadAsync(converted.Stream.SafeFileHandle,buffer.AsMemory(0,(int)Math.Min(buffer.Length,selection.Length-sent)),
                    selection.Offset+sent,token).ConfigureAwait(false);
                if(count==0)throw new EndOfStreamException();
                if(!Authorized())return true;
                await network.WriteAsync(buffer.AsMemory(0,count),token).ConfigureAwait(false);
                sent+=count;Interlocked.Add(ref transferred,count);
            }
            return true;
        }
    }
    private static Task Header(Stream network,string status,string mime,long length,CancellationToken token,string extra="")=>
        network.WriteAsync(Encoding.ASCII.GetBytes(FormattableString.Invariant($"HTTP/1.1 {status}\r\nDAAP-Server: MultiTunnelDL/1.0\r\nContent-Type: {mime}\r\nContent-Length: {length}\r\nConnection: close\r\nCache-Control: no-store\r\n{extra}\r\n")).AsMemory(),token).AsTask();
    private static async Task Reply(Stream network,string status,byte[] bytes,bool head,CancellationToken token,string mime="application/x-dmap-tagged",string extra="")
    {
        await Header(network,status,mime,bytes.Length,token,extra).ConfigureAwait(false);
        if(!head&&bytes.Length>0)await network.WriteAsync(bytes,token).ConfigureAwait(false);
    }
    public ValueTask DisposeAsync(){lock(closeGate)return new(closing??=Close());}
    private async Task Close()
    {
        await lifetime.CancelAsync().ConfigureAwait(false);
        if(listener!=null)await listener.DisposeAsync().ConfigureAwait(false);
        if(mpd!=null)await mpd.DisposeAsync().ConfigureAwait(false);
        if(slim!=null)await slim.DisposeAsync().ConfigureAwait(false);
        await Task.WhenAll(serve,guard,advertise).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        rokuAudio?.Dispose();
        CloseCatalog();updates.Dispose();lifetime.Dispose();
    }
}
