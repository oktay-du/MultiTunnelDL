namespace MultiTunnelDL.Core;

public sealed record MediaBookmark(string Id,string Name,int PositionMs,DateTimeOffset Created,DateTimeOffset Modified);
public sealed record MediaBookmarkView(string ItemId,MediaBookmark[] Items,string Revision,int PreviousVersionBookmarks=0);
public sealed record MediaBookmarkChange(string ItemId,string? BookmarkId=null,string? Name=null,int? PositionMs=null,
    bool Remove=false,string? Revision=null,bool Confirm=false);
public sealed record WindowsMediaModeView(string Mode,string Revision);
public sealed record WindowsMediaModeChange(string Mode,string? Revision=null,bool Confirm=false);
internal sealed record StoredMediaBookmarks(string ItemId,MediaBookmark[] Items);

internal static partial class TheaterCatalog
{
    internal static WindowsMediaModeView ReviewWindowsMediaMode()
    {
        lock(Gate)
        {
            string mode=WindowsMediaMode();
            return new(mode,TvLibrary.Hash(Storage.Root+"\n"+mode));
        }
    }
    internal static WindowsMediaModeView ChangeWindowsMediaMode(WindowsMediaModeChange change)
    {
        lock(Gate)
        {
            var review=ReviewWindowsMediaMode();
            if(!change.Confirm || review.Revision!=change.Revision)
                throw new FormatException(I18n.Diagnostic("Re-check and confirm Windows Media Control.", "e27d5a0a8a89"));
            SetWindowsMediaMode(change.Mode);
            return ReviewWindowsMediaMode();
        }
    }
    internal static MediaBookmarkView MediaBookmarks(string item,string fingerprint)
    {
        lock(Gate)return BookmarkView(Read(),item,fingerprint);
    }
    private static MediaBookmarkView BookmarkView(TheaterData data,string item,string fingerprint)
    {
        string key=TvLibrary.Hash(item+"\n"+fingerprint);
        var current=data.MediaBookmarks.GetValueOrDefault(key)?.Items??[];
        var ordered=current.OrderBy(bookmark=>bookmark.PositionMs).ThenBy(bookmark=>bookmark.Created).ToArray();
        int earlier=data.MediaBookmarks.Where(pair=>pair.Key!=key && pair.Value.ItemId==item).Sum(pair=>pair.Value.Items.Length);
        string revision=TvLibrary.Hash(System.Text.Json.JsonSerializer.Serialize(new{Profile=Storage.Root,Item=item,Key=key,Items=ordered},Storage.Json));
        return new(item,ordered,revision,earlier);
    }
    internal static MediaBookmarkView SaveMediaBookmark(MediaBookmarkChange change,string fingerprint)
    {
        lock(Gate)
        {
            var data=Read();
            var view=BookmarkView(data,change.ItemId,fingerprint);
            if(!change.Confirm || change.Revision!=view.Revision)
                throw new FormatException(I18n.Diagnostic("Check and confirm bookmarks and file status again.", "1dc78881dc8d"));
            string key=TvLibrary.Hash(change.ItemId+"\n"+fingerprint);
            var items=view.Items.ToList();
            int index=change.BookmarkId==null?-1:items.FindIndex(bookmark=>bookmark.Id==change.BookmarkId);
            if(change.BookmarkId!=null && index<0)throw new FormatException(I18n.Diagnostic("Bookmarks not found.", "4b269cf9164e"));
            if(change.Remove)
            {
                if(index<0)throw new FormatException(I18n.Diagnostic("Select a bookmark to remove.", "97c23f8c5528"));
                items.RemoveAt(index);
            }
            else
            {
                var previous=index<0?null:items[index];
                int position=change.PositionMs??previous?.PositionMs??-1;
                string name=TvLibrary.Title(change.Name??previous?.Name,120);
                if(position is <0 or >604800000 || name.Length==0 ||
                    change.Name is {Length:>120})throw new FormatException(I18n.Diagnostic("Check the bookmark name and time position.", "dcd4bf466526"));
                var now=DateTimeOffset.UtcNow;
                var next=new MediaBookmark(previous?.Id??Guid.NewGuid().ToString("N"),name,position,previous?.Created??now,now);
                if(index>=0)items[index]=next;
                else
                {
                    if(items.Count>=128 || !data.MediaBookmarks.ContainsKey(key) && data.MediaBookmarks.Count>=4096)
                        throw new FormatException(I18n.Diagnostic("The local bookmark limit has been reached.", "646038649aae"));
                    items.Add(next);
                }
            }
            if(items.Count==0)data.MediaBookmarks.Remove(key);
            else data.MediaBookmarks[key]=new(change.ItemId,items.ToArray());
            Save(data);
            return BookmarkView(data,change.ItemId,fingerprint);
        }
    }
}

public sealed partial class Engine
{
    public static WindowsMediaModeView WindowsMediaPreferences()=>TheaterCatalog.ReviewWindowsMediaMode();
    public WindowsMediaModeView ChangeWindowsMediaPreferences(WindowsMediaModeChange change)
    {
        lock(gate)return TheaterCatalog.ChangeWindowsMediaMode(change);
    }
    private static string ChapterMediaFile(State state,string id)
    {
        TvLibrary.Require();
        if(string.IsNullOrWhiteSpace(id) || id.Length>192)throw new FormatException(I18n.Diagnostic("Select a finished audio or video file.", "d37a2efbc9aa"));
        DownloadItem? item;
        if(id.StartsWith("file-",StringComparison.Ordinal))
        {
            var local=TheaterCatalog.Snapshot().Files.GetValueOrDefault(id)??throw new FormatException(I18n.Diagnostic("Library entry missing.", "cdcc9942768f"));
            item=TheaterCatalog.Link(local);
            _=TheaterCatalog.PlaybackFile(id);
        }
        else item=state.Jobs.FirstOrDefault(job=>job.Id==id && job.Status=="Finished");
        if(item==null || MediaType(item) is not ("music" or "audiobook" or "podcast" or "movie" or "episode"))
            throw new FormatException(I18n.Diagnostic("Select a finished audio or video file.", "d37a2efbc9aa"));
        return LocalShareFiles.ValidatePath(item.File);
    }
    private static string MediaFingerprint(FileStream input)=>input.Length.ToString(System.Globalization.CultureInfo.InvariantCulture)+
        "\n"+File.GetLastWriteTimeUtc(input.Name).Ticks.ToString(System.Globalization.CultureInfo.InvariantCulture)+"\n"+LocalShareFiles.SampleSha256(input);

    public async Task<MediaChapterIndex> InspectMediaChapters(string id,CancellationToken token)
    {
        string path,root,ffmpeg;
        lock(gate){root=Storage.Root;path=ChapterMediaFile(state,id);ffmpeg=state.Settings.HlsFfmpegPath;}
        using var input=LocalShareFiles.Open(path,true);
        string fingerprint=MediaFingerprint(input);
        EmbeddedMediaChapters? embedded=null,sidecar=null;
        string? status=null;
        try{embedded=await MediaMuxer.ReadMediaChapters(ffmpeg,path,token).ConfigureAwait(false);}
        catch(Exception error) when(error is IOException or FormatException or UnauthorizedAccessException or
            System.Text.Json.JsonException or InvalidOperationException)
        {status="The embedded chapters could not be read with the local media check.";}
        if(embedded?.Chapters.Length is null or 0)
        {
            try{sidecar=CueChapters.Read(path,embedded?.DurationMs);}
            catch(Exception error) when(error is IOException or FormatException or UnauthorizedAccessException or System.Text.DecoderFallbackException)
            {status="The local CUE file of the same name could not be read.";}
        }
        token.ThrowIfCancellationRequested();
        lock(gate)
        {
            TvLibrary.Require(root);
            if(ChapterMediaFile(state,id)!=path || MediaFingerprint(input)!=fingerprint || state.Settings.HlsFfmpegPath!=ffmpeg)
                throw new IOException(I18n.Diagnostic("The file or media helper was changed during the chapter check.", "618353f2a936"));
        }
        var chapters=embedded?.Chapters is {Length:>0} found?found:sidecar?.Chapters??[];
        return new(id,Path.GetFileName(path),embedded?.DurationMs??sidecar?.DurationMs,chapters,
            embedded?.Title??sidecar?.Title,embedded?.Artist??sidecar?.Artist,embedded?.Album??sidecar?.Album,
            embedded?.Genre,embedded?.Year,chapters.FirstOrDefault()?.Source,
            status??(chapters.Length==0?embedded==null?"Set up FFprobe or add a CUE file of the same name.":"There are no chapters.":null));
    }
    public MediaBookmarkView MediaBookmarks(string id)
    {
        lock(gate)
        {
            using var input=LocalShareFiles.Open(ChapterMediaFile(state,id),true);
            return TheaterCatalog.MediaBookmarks(id,MediaFingerprint(input));
        }
    }
    public static MediaBookmarkView SavedMediaBookmarks(string id)
    {
        using var input=LocalShareFiles.Open(ChapterMediaFile(Storage.Read(),id),true);
        return TheaterCatalog.MediaBookmarks(id,MediaFingerprint(input));
    }
    public static MediaArtworkInfo SavedMediaArtwork(string id,CancellationToken token)
    {
        string profile=Storage.Root;string path=ChapterMediaFile(Storage.Read(),id);
        using var file=LocalShareFiles.Open(path,true);
        string fingerprint=MediaFingerprint(file);
        var picture=MediaEmbeddedArtwork.Read(path,token);
        token.ThrowIfCancellationRequested();TvLibrary.Require(profile);
        if(MediaFingerprint(file)!=fingerprint)throw new IOException(I18n.Diagnostic("The media file has been changed.", "8b14f8c4c6a4"));
        return picture==null?new(id,false):new(id,true,picture.Mime,picture.Source,picture.Bytes.Length);
    }
    public MediaBookmarkView SaveMediaBookmark(MediaBookmarkChange change)
    {
        lock(gate)
        {
            using var input=LocalShareFiles.Open(ChapterMediaFile(state,change.ItemId),true);
            return TheaterCatalog.SaveMediaBookmark(change,MediaFingerprint(input));
        }
    }
}
