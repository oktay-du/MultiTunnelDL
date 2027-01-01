using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace MultiTunnelDL.Core;

public sealed record WatchTitleChange(string Title,string Section,int? Year=null,int? Season=null,EpisodeSpan[]? Episodes=null,
    string Version="",string? Description=null,string? Genre=null,string? Revision=null,bool Confirm=false);
public sealed record WatchTitleView(string Id,string Title,string Section,int? Year,int? Season,EpisodeSpan[] Episodes,
    string Version,DateTimeOffset Added,string Revision);
public sealed record WatchTitleReview(WatchTitleView Title,string Revision,bool Existing);
public sealed record WatchTitleRemoval(string Id,string Revision,bool Confirm);
internal sealed record StoredWatchTitle(WatchTitleView View,FilmCard Card,SearchMedia Format);

internal static partial class TheaterCatalog
{
    private static WatchTitleChange NormalizeWatch(WatchTitleChange request)
    {
        string title=TvLibrary.Title(request.Title,200);
        string section=ContentCategories.NormalizeCategory(request.Section??"");
        section=ContentCategories.Restriction(section,null,ContentCategories.Subjects(title))??section;
        var episodes=request.Episodes??[];
        if(title=="" || request.Title==null || request.Title.Length>200 || request.Year is <1800 or >2200 ||
            request.Season is <0 or >9999 || episodes.Length>32 ||
            episodes.Any(span=>span==null || span.From<0 || span.To<span.From || span.To>99999) ||
            request.Season==null && episodes.Length>0)
            throw new FormatException(I18n.Diagnostic("Check title, category, year and desired sequence.", "5e4451ef386a"));
        return request with{Title=title,Section=section,Episodes=episodes.Distinct().OrderBy(span=>span.From).ThenBy(span=>span.To).ToArray(),
            Version=TvLibrary.Title(request.Version,100),Description=request.Description==null?null:Clean(request.Description,1800),
            Genre=request.Genre==null?null:Clean(request.Genre,180)};
    }
    internal static string WatchKey(WatchTitleChange request)
    {
        var clean=NormalizeWatch(request);
        string canonical=Regex.Replace(clean.Title.ToLowerInvariant(),@"[^\p{L}\p{N}]+"," ").Trim();
        if(canonical=="")throw new FormatException(I18n.Diagnostic("Enter a meaningful title.", "bbc63ab50676"));
        return "watch-"+TvLibrary.Hash(clean.Section+"\n"+canonical+"\n"+clean.Year+"\n"+clean.Season+
            "\n"+string.Join(",",clean.Episodes!.Select(span=>span.From+"-"+span.To)));
    }
    private static (WatchTitleChange Clean,WatchTitleReview Review) ReviewWatch(TheaterData data,WatchTitleChange request)
    {
        var clean=NormalizeWatch(request);
        string id=WatchKey(clean);
        var prior=data.WatchTitles.GetValueOrDefault(id)?.View;
        string revision=TvLibrary.Hash(JsonSerializer.Serialize(new{Profile=Storage.Root,Id=id,Current=prior?.Revision,
            Change=clean with{Revision=null,Confirm=false}},Storage.Json));
        var view=new WatchTitleView(id,clean.Title,clean.Section,clean.Year,clean.Season,clean.Episodes!,
            clean.Version,prior?.Added??DateTimeOffset.UtcNow,prior?.Revision??"");
        return (clean,new(view,revision,prior!=null));
    }

    internal static WatchTitleView[] WatchTitles()
    {
        lock(Gate)return Read().WatchTitles.Values.Select(item=>item.View).OrderByDescending(item=>item.Added).ToArray();
    }
    internal static WatchTitleReview PreviewWatchTitle(WatchTitleChange request)
    {
        lock(Gate)return ReviewWatch(Read(),request).Review;
    }

    internal static WatchTitleView SaveWatchTitle(WatchTitleChange request,FilmCard? details=null,SearchMedia? format=null)
    {
        lock(Gate)
        {
            var data=Read();
            var (clean,review)=ReviewWatch(data,request);
            if(!request.Confirm || request.Revision!=review.Revision)
                throw new FormatException(I18n.Diagnostic("Reconfirm the desired title for the watchlist.", "173022d6b46a"));
            if(!review.Existing && data.WatchTitles.Count>=2000)
                throw new FormatException(I18n.Diagnostic("The list already contains 2,000 titles.", "f8f3b4213732"));
            var previous=data.WatchTitles.GetValueOrDefault(review.Title.Id);
            var supplied=details??previous?.Card??new();
            // Only descriptive metadata is retained. Search URLs, credentials, local paths,
            // peer addresses and temporary download links never become watch-list entries.
            string? Artwork(string? value)=>GalleryImageAddress(value,out var image)?image.AbsoluteUri:null;
            var card=new FilmCard(Title:clean.Title,Year:clean.Year?.ToString(CultureInfo.InvariantCulture)??"",
                Genre:clean.Genre??Clean(supplied.Genre,180),Plot:clean.Description??Clean(supplied.Plot,1800),
                Cast:Clean(supplied.Cast,520),Duration:Math.Clamp(supplied.Duration,0,24*60*60*1000),
                Section:clean.Section,Credit:Clean(supplied.Credit,100),Director:Clean(supplied.Director,180),
                Studio:Clean(supplied.Studio,180),Collection:Clean(supplied.Collection,180),Platform:Clean(supplied.Platform,100),
                Publisher:Clean(supplied.Publisher,180),ProductVersion:clean.Version,Identifier:Clean(supplied.Identifier,120),
                RemotePoster:Artwork(supplied.RemotePoster),RemoteBackdrop:Artwork(supplied.RemoteBackdrop));
            var media=(format??previous?.Format??new SearchMedia()) with
            {Year=clean.Year,Season=clean.Season,Episodes=clean.Episodes};
            var view=review.Title with{Revision=Guid.NewGuid().ToString("N")};
            data.WatchTitles[view.Id]=new(view,card,media);
            Save(data);
            return view;
        }
    }

    internal static object RemoveWatchTitle(WatchTitleRemoval request)
    {
        lock(Gate)
        {
            var data=Read();
            if(!request.Confirm || !data.WatchTitles.TryGetValue(request.Id,out var current) || current.View.Revision!=request.Revision)
                throw new FormatException(I18n.Diagnostic("Check the current remembered title again and confirm the removal.", "9ac360656028"));
            data.WatchTitles.Remove(request.Id);
            Save(data);
            return new{request.Id,Removed=true};
        }
    }
}

public sealed partial class Engine
{
    public static WatchTitleView[] SavedWatchTitles()=>TheaterCatalog.WatchTitles();
    public static WatchTitleReview ReviewWatchTitle(WatchTitleChange request)=>TheaterCatalog.PreviewWatchTitle(request);
    public WatchTitleView SaveWatchTitle(WatchTitleChange request)=>TheaterCatalog.SaveWatchTitle(request);
    public object RemoveWatchTitle(WatchTitleRemoval request)=>TheaterCatalog.RemoveWatchTitle(request);
}
