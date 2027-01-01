using System.Net;
using System.Xml;

namespace MultiTunnelDL.Core;

public sealed partial class Engine
{
    private sealed record DlnaLibraryDraft(DlnaLibraryReview Review,LocalLink Link,IPAddress Receiver,
        DlnaLibraryServer.FileInput[] Files,string Profile,string Ffmpeg);
    private sealed record DlnaLibraryChangeDraft(DlnaLibraryServer Server,DlnaLibraryChangeReview Review,
        DlnaLibraryServer.FileInput[] Add,string[] Remove);
    private readonly SemaphoreSlim dlnaLibraryActions=new(1,1);
    private DlnaLibraryServer? dlnaLibrary;
    private static string DlnaLabel(string? input,string fallback)
    {
        string text=TvLibrary.Title(input,180);
        text=new string(text.Where(XmlConvert.IsXmlChar).ToArray());
        return text==""?fallback:text;
    }
    private static DlnaLibraryServer.FileInput DlnaMediaInput(State state,TheaterData library,WindowsShareSelection file,string id,
        DlnaStreamingOptions streaming,bool includeMetadata,bool includeArtwork)
    {
        if(file.Bytes<=0)throw new FormatException(I18n.Diagnostic("One of the selected media files is empty.", "2093488bc2e8"));
        string mime=TheaterMediaFiles.Mime(file.Path);
        string title=DlnaLabel(Path.GetFileNameWithoutExtension(file.Path),"Medium");
        DlnaLibraryMetadata? metadata=null;
        if(includeMetadata)
        {
            var job=state.Jobs.FirstOrDefault(item=>item.Id==file.Id&&item.Status=="Finished");
            var local=library.Files.GetValueOrDefault(file.Id);
            if(job==null&&local==null)
            {
                var matches=state.Jobs.Where(item=>item.Status=="Finished"&&string.Equals(item.File,file.Path,StringComparison.OrdinalIgnoreCase)).Take(2).ToArray();
                if(matches.Length==1)job=matches[0];
                local=library.Files.Values.FirstOrDefault(item=>string.Equals(item.File,file.Path,StringComparison.OrdinalIgnoreCase));
            }
            string? itemId=job?.Id??local?.Id;
            var card=itemId==null?null:library.Cards.GetValueOrDefault(itemId);
            var media=job?.SearchDetails;
            string? Clean(string? value,int maximum)
            {
                string text=new(TvLibrary.Title(value,maximum).Where(XmlConvert.IsXmlChar).ToArray());
                return text.Length==0?null:text;
            }
            if(Clean(card?.Title,180) is {} savedTitle)title=savedTitle;
            string? date=Clean(card?.Year,4)??media?.Year?.ToString(System.Globalization.CultureInfo.InvariantCulture);
            if(date is not {Length:4}||!date.All(char.IsAsciiDigit))date=null;
            metadata=new(Clean(media?.Artist,160),Clean(media?.Album,160),Clean(card?.Genre,160),date,Clean(card?.Plot,1800),
                Clean(card?.Director,160),Clean(card?.Cast,520),card?.Duration is >0?card.Duration:null);
        }
        return new(id,file.Path,title,mime,file.Bytes,file.Modified,file.Sample,
            streaming.Enabled?DlnaLiveTranscode.AlternateMime(file.Path,mime):null,metadata,includeArtwork);
    }
    private static DlnaLibraryDraft ReviewDlnaLibrary(State state,DlnaLibraryRequest request)
    {
        TvLibrary.Require();
        if(!NetworkPermits(state.Settings,"https","offer"))throw new IOException(I18n.Diagnostic("Media releases are blocked in the network functions.", "9608a5d42a44"));
        if(request.Minutes is <1 or >240)
            throw new FormatException(I18n.Diagnostic("Select Private Adapter and Receiver IP as well as a release time up to four hours.", "3b60741821b6"));
        var link=LocalLink.Select(request.Adapter,request.AdapterId);var receiver=link.Peer(request.Receiver);
        if(link.IsIpv6)throw new FormatException(I18n.Diagnostic("The DLNA library requires a private IPv4 address.", "b16c0540d38c"));
        var adapter=link.Address;
        var streaming=DlnaLiveTranscode.Validate(request.Streaming);
        string ffmpeg=streaming.Enabled?MediaMuxer.LocalExecutable(state.Settings.HlsFfmpegPath):"";
        if(streaming.Enabled&&ffmpeg.Length==0)throw new FormatException(I18n.Diagnostic("FFmpeg in the video helpers set up.", "c0e02f5eace8"));
        string name=DlnaLabel(request.Name,"MultiTunnelDL Medienbibliothek");
        var selected=ReviewWindowsShare(state,new(request.Items,request.Paths));
        var library=request.IncludeMetadata?TheaterCatalog.Snapshot():new TheaterData();
        var files=selected.Files.Select((file,index)=>DlnaMediaInput(state,library,file,"media"+(index+1),streaming,
            request.IncludeMetadata,request.IncludeArtwork)).ToArray();
        string revision=BroadcastRevision(new{Profile=Storage.Root,Name=name,Adapter=link.View,Receiver=receiver.ToString(),
            request.Minutes,request.Discovery,Files=files,Streaming=streaming,Ffmpeg=ffmpeg,request.GroupByType,request.IncludeMetadata,request.IncludeArtwork});
        return new(new(revision,name,adapter.ToString(),receiver.ToString(),
            files.Select(DlnaLibraryServer.PublicFile).ToArray(),
            request.Minutes,request.Discovery,streaming,link.View.Id,request.GroupByType,request.IncludeMetadata,request.IncludeArtwork),
            link,receiver,files,Storage.Root,ffmpeg);
    }
    public DlnaLibraryReview PreviewDlnaLibrary(DlnaLibraryRequest request)
    {lock(gate)return ReviewDlnaLibrary(state,request).Review;}
    public static DlnaLibraryReview SavedDlnaLibraryPreview(DlnaLibraryRequest request)=>ReviewDlnaLibrary(Storage.Read(),request).Review;
    public DlnaLibraryStatus DlnaLibraryState()
    {TvLibrary.Require();lock(gate)return dlnaLibrary?.View()??new();}
    public DlnaLibraryCatalog DlnaLibraryCatalogCurrent()
    {
        TvLibrary.Require();
        lock(gate)return dlnaLibrary is {Active:true} current?current.PublicCatalog():new(null,0,[]);
    }
    private DlnaLibraryChangeDraft ReviewDlnaLibraryChange(DlnaLibraryChangeRequest request)
    {
        TvLibrary.Require();
        if(dlnaLibrary is not {Active:true} server||server.Id!=request.Id||!NetworkPermits(state.Settings,"https","offer"))
            throw new IOException(I18n.Diagnostic("The selected private media library is no longer active.", "d90f71d93b73"));
        var current=server.ReviewCatalog();
        string[] remove=request.RemoveIds??[];
        if(remove.Length>32||remove.Any(string.IsNullOrWhiteSpace)||remove.Distinct(StringComparer.Ordinal).Count()!=remove.Length)
            throw new FormatException(I18n.Diagnostic("Select each media file to be removed once.", "f268366123b8"));
        var removals=current.Files.Where(item=>remove.Contains(item.Id,StringComparer.Ordinal)).ToArray();
        if(removals.Length!=remove.Length)throw new IOException(I18n.Diagnostic("A selected media file is no longer shared.", "2da299b1d4af"));
        var addItems=request.AddItems??[];var addPaths=request.AddPaths??[];
        if(addItems.Length+addPaths.Length==0&&remove.Length==0)throw new FormatException(I18n.Diagnostic("Select media to add or remove.", "db23b89d8ced"));
        WindowsShareSelection[] additions=addItems.Length+addPaths.Length==0?[]:ReviewWindowsShare(state,new(addItems,addPaths)).Files;
        var library=current.IncludeMetadata?TheaterCatalog.Snapshot():new TheaterData();
        var files=additions.Select(item=>
        {
            string id="media-"+BroadcastRevision(new{server.Id,current.UpdateId,item.Path,item.Bytes,item.Modified,item.Sample})[..32];
            return DlnaMediaInput(state,library,item,id,current.Streaming,current.IncludeMetadata,current.IncludeArtwork);
        }).ToArray();
        var result=current.Files.Where(item=>!remove.Contains(item.Id,StringComparer.Ordinal)).Concat(files).ToArray();
        if(result.Length>32||result.Select(item=>item.Path).Distinct(StringComparer.OrdinalIgnoreCase).Count()!=result.Length)
            throw new FormatException(I18n.Diagnostic("Share a maximum of 32 different media files.", "ab6508d6f662"));
        var sorted=remove.OrderBy(item=>item,StringComparer.Ordinal).ToArray();
        string revision=BroadcastRevision(new{Profile=Storage.Root,server.Id,current.UpdateId,Add=files,Remove=sorted});
        var review=new DlnaLibraryChangeReview(revision,server.Id,current.UpdateId,
            files.Select(DlnaLibraryServer.PublicFile).ToArray(),removals.Select(DlnaLibraryServer.PublicFile).ToArray(),
            result.Select(DlnaLibraryServer.PublicFile).ToArray());
        return new(server,review,files,sorted);
    }
    public DlnaLibraryChangeReview PreviewDlnaLibraryChange(DlnaLibraryChangeRequest request)
    {lock(gate)return ReviewDlnaLibraryChange(request).Review;}
    public async Task<DlnaLibraryCatalog> ApplyDlnaLibraryChange(DlnaLibraryChangeRequest request,CancellationToken token)
    {
        if(offlineFixture||!request.Confirm)throw new FormatException(I18n.Diagnostic("Confirm the change of the selected media library.", "a42108701cb5"));
        await dlnaLibraryActions.WaitAsync(token).ConfigureAwait(false);
        try
        {
            DlnaLibraryChangeDraft draft;
            lock(gate)
            {
                draft=ReviewDlnaLibraryChange(request);
                if(request.Revision!=draft.Review.Revision)throw new IOException(I18n.Diagnostic("The media library or file selection has been changed since the preview.", "23f5b08890ea"));
            }
            return await Task.Run(()=>draft.Server.UpdateCatalog(draft.Review.UpdateId,draft.Add,draft.Remove,token),token).ConfigureAwait(false);
        }
        finally{dlnaLibraryActions.Release();}
    }
    public async Task<DlnaLibraryStatus> StartDlnaLibrary(DlnaLibraryRequest request,CancellationToken token)
    {
        if(offlineFixture)throw new IOException(I18n.Diagnostic("The media server is switched off in offline mode.", "70d83697ec9d"));
        await dlnaLibraryActions.WaitAsync(token).ConfigureAwait(false);
        try
        {
            DlnaLibraryDraft draft;DlnaLibraryServer? previous;
            lock(gate)
            {
                draft=ReviewDlnaLibrary(state,request);
                if(!request.Confirm || request.Revision!=draft.Review.Revision)
                    throw new FormatException(I18n.Diagnostic("Re-examine and confirm the private media library.", "9fa61d1eebce"));
                if(dlnaLibrary?.Active==true)throw new IOException(I18n.Diagnostic("A media server release is already running.", "12b35c1c5aee"));
                previous=dlnaLibrary;dlnaLibrary=null;
            }
            if(previous!=null)await previous.DisposeAsync().ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            bool Allowed()=>!LocalUsers.Locked && Storage.Root==draft.Profile && !lifetime.IsCancellationRequested &&
                AllowsNetworkAction("https","offer")&&draft.Link.Available();
            var created=await Task.Run(()=>new DlnaLibraryServer(draft.Review.Name,draft.Link,draft.Receiver,draft.Files,draft.Review.Minutes,
                draft.Review.Discovery,Allowed,lifetime.Token,draft.Review.Streaming,draft.Ffmpeg,draft.Review.GroupByType,
                draft.Review.IncludeMetadata,draft.Review.IncludeArtwork),token).ConfigureAwait(false);
            try
            {
                lock(gate)
                {
                    TvLibrary.Require(draft.Profile);
                    if(!Allowed() || token.IsCancellationRequested)throw new IOException(I18n.Diagnostic("The media release was revoked.", "93644e517c0c"));
                    dlnaLibrary=created;return created.View();
                }
            }
            catch{await created.DisposeAsync().ConfigureAwait(false);throw;}
        }
        finally{dlnaLibraryActions.Release();}
    }
    public async Task<bool> StopDlnaLibrary(DlnaLibraryStop request,CancellationToken token)
    {
        if(!request.Confirm)throw new FormatException(I18n.Diagnostic("Confirm the stop of media release.", "781639026bb1"));
        await dlnaLibraryActions.WaitAsync(token).ConfigureAwait(false);
        try
        {
            DlnaLibraryServer? current;
            lock(gate)
            {
                TvLibrary.Require();
                current=dlnaLibrary;
                if(current?.Id!=request.Id)return false;
                dlnaLibrary=null;
            }
            await current!.DisposeAsync().ConfigureAwait(false);return true;
        }
        finally{dlnaLibraryActions.Release();}
    }
    private async Task FinishDlnaLibrary()
    {
        await dlnaLibraryActions.WaitAsync().ConfigureAwait(false);
        try
        {
            DlnaLibraryServer? current;
            lock(gate){current=dlnaLibrary;dlnaLibrary=null;}
            if(current!=null)await current.DisposeAsync().ConfigureAwait(false);
        }
        finally{dlnaLibraryActions.Release();}
    }
}
