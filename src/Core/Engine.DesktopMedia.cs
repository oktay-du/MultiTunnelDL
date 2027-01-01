namespace MultiTunnelDL.Core;

public sealed record DesktopMediaRequest(string Id,string Action,string? Revision=null,bool Confirm=false,int? Page=null,string? Resource=null);
public sealed record DesktopMediaReview(string Id,string Title,string Action,string Kind,string Revision,int Available=1,int Total=1,int? Page=null,ReaderLayoutResource? Resource=null);
public sealed record DesktopMediaReceipt(string Id,string Action,bool Submitted);
internal sealed record DesktopMediaLaunch(string Profile,DesktopMediaRequest Request);

public sealed partial class Engine
{
    internal event Action<DesktopMediaLaunch>? DesktopMediaRequested;
    private static (DownloadItem[] Items,DesktopMediaReview Review) ReviewDesktopMedia(State state,DesktopMediaRequest request)
    {
        TvLibrary.Require();
        var catalog=TheaterCatalog.Snapshot();
        if(request.Action is not ("read" or "read-media")&&(request.Page.HasValue||request.Resource!=null))throw new FormatException(I18n.Diagnostic("Page and resource belong to a book.", "8cea3b8ff51f"));
        if(request.Action=="playlist")
        {
            var playlist=catalog.Playlists.GetValueOrDefault(request.Id)??throw new FormatException(I18n.Diagnostic("Playlist not found.", "4340acc698e8"));
            var jobs=state.Jobs.ToDictionary(j=>j.Id,StringComparer.Ordinal);
            var available=new List<DownloadItem>();
            var revisions=new List<string>();
            foreach(string id in playlist.Items)
            {
                try
                {
                    var single=ReviewSingleDesktopMedia(jobs.GetValueOrDefault(id),catalog,new(id,"play"));
                    available.Add(single.Item);revisions.Add(single.Review.Revision);
                }
                catch(Exception error) when(error is IOException or FormatException or UnauthorizedAccessException or ArgumentException)
                {revisions.Add("unavailable:"+id);}
            }
            if(available.Count==0)throw new FormatException(I18n.Diagnostic("No available media file in this playlist.", "27664915edcd"));
            string playlistRevision=BroadcastRevision(new{Profile=Storage.Root,playlist.Id,playlist.Revision,Items=revisions});
            return (available.ToArray(),new(playlist.Id,playlist.Name,"playlist","playlist",playlistRevision,available.Count,playlist.Items.Length));
        }
        var reviewed=ReviewSingleDesktopMedia(state.Jobs.FirstOrDefault(j=>j.Id==request.Id),catalog,request);
        return ([reviewed.Item],reviewed.Review);
    }
    private static (DownloadItem Item,DesktopMediaReview Review) ReviewSingleDesktopMedia(DownloadItem? item,TheaterData catalog,DesktopMediaRequest request)
    {
        LibraryFile? reference=null;
        if(item==null && request.Id.StartsWith("file-",StringComparison.Ordinal))
        {
            if(catalog.Files.TryGetValue(request.Id,out var local))
            {
                reference=local;item=TheaterCatalog.Link(local);
            }
        }
        if(item==null || item.Status!="Finished" || string.IsNullOrWhiteSpace(item.File))
            throw new FormatException(I18n.Diagnostic("Select a complete stored medium.", "6fe9b67bea63"));
        using var input=LocalShareFiles.Open(item.File,true);
        long modified=File.GetLastWriteTimeUtc(input.Name).Ticks;
        if(reference!=null && (input.Length!=reference.Size || modified!=reference.Ticks))
            throw new IOException(I18n.Diagnostic("The file has been changed. Please add it to the library again.", "0cc03be374de"));
        string? kind=MediaType(item);
        bool image=Path.GetExtension(input.Name).ToLowerInvariant() is ".jpg" or ".jpeg" or ".png" or ".bmp";
        bool readable=LibraryReader.Supports(input.Name);
        string display=request.Action switch
        {
            "play" when kind is "movie" or "episode" or "music" or "audiobook" or "podcast"=>kind,
            "read" when readable=>"document",
            "read-media" when readable=>"document-media",
            "view" when image=>"image",
            _=>throw new FormatException(I18n.Diagnostic("This media does not support the selected local playback action.", "c3edaa8a8a7c"))
        };
        string title=TvLibrary.Title(catalog.Cards.GetValueOrDefault(item.Id)?.Title);
        if(title=="")title=TvLibrary.Title(TaskName(item),180);
        ReaderLayoutResource? resource=null;
        if(request.Page.HasValue||request.Action=="read-media")
        {
            if(request.Page==null||request.Page.Value<0)throw new FormatException(I18n.Diagnostic("Select a valid book page.", "2ef6ae5bff08"));
            using var document=new LibraryReader(input.Name,CancellationToken.None);
            if(request.Page.Value>=document.Count)throw new FormatException(I18n.Diagnostic("Page outside the document.", "dddbe2e5f928"));
            if(request.Action=="read-media")
            {
                if(string.IsNullOrWhiteSpace(request.Resource))throw new FormatException(I18n.Diagnostic("Select an embedded sound or video file.", "dac96b9d4a61"));
                resource=document.LayoutMedia(request.Page.Value,request.Resource);
            }
        }
        if(request.Action!="read-media"&&request.Resource!=null)throw new FormatException(I18n.Diagnostic("The media resource is part of embedded playback.", "95e32255654c"));
        string revision=BroadcastRevision(new{Profile=Storage.Root,item.Id,item.Status,request.Action,request.Page,Resource=resource,File=input.Name,
            Bytes=input.Length,Modified=modified});
        return (item,new(item.Id,title,request.Action,display,revision,Page:request.Page,Resource:resource));
    }
    public static DesktopMediaReview SavedDesktopMediaReview(DesktopMediaRequest request)=>
        ReviewDesktopMedia(Storage.Read(),request).Review;

    public DesktopMediaReceipt SubmitDesktopMedia(DesktopMediaRequest request)
    {
        DesktopMediaLaunch launch;
        Action<DesktopMediaLaunch> handler;
        lock(gate)
        {
            var reviewed=ReviewDesktopMedia(state,request).Review;
            if(!request.Confirm || request.Revision!=reviewed.Revision)
                throw new FormatException(I18n.Diagnostic("Re-examine and confirm the local media action.", "b6287e2cd2c8"));
            handler=DesktopMediaRequested??throw new FormatException(I18n.Diagnostic("To open a player, launch the desktop app.", "38b3c74672f6"));
            launch=new(Storage.Root,request);
        }
        handler(launch);
        return new(request.Id,request.Action,true);
    }
    internal DownloadItem[] ResolveDesktopMedia(DesktopMediaLaunch launch)
    {
        lock(gate)
        {
            TvLibrary.Require(launch.Profile);
            var reviewed=ReviewDesktopMedia(state,launch.Request);
            if(!launch.Request.Confirm || reviewed.Review.Revision!=launch.Request.Revision)
                throw new FormatException(I18n.Diagnostic("The media file has been changed.", "8b14f8c4c6a4"));
            return reviewed.Items;
        }
    }
}
