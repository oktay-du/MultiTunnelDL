using MultiTunnelDL.Core;
using System.Globalization;

internal sealed partial class TheaterWindow
{
    private static WatchTitleChange WatchRequest(Entry entry)
    {
        string title=BaseTitle(entry);
        if(string.IsNullOrWhiteSpace(title))title=entry.Title;
        int? year=int.TryParse(entry.Year,NumberStyles.None,CultureInfo.InvariantCulture,out int value)?value:entry.Format.Year;
        return new(title,entry.Section,year,entry.Track?.Season??entry.Format.Season,
            entry.Track?.Episodes??entry.Format.Episodes,Release(entry).Version);
    }
    private bool IsBookmarked(Entry entry)
    {
        if(entry.Watch || !entry.Remote)return saved.Contains(entry.Job.Id);
        try{return shelfData.WatchTitles.ContainsKey(TheaterCatalog.WatchKey(WatchRequest(entry)));}
        catch(FormatException){return false;}
    }
    private void ToggleBookmark(Entry entry)
    {
        if(entry.Broadcast!=null)return;
        if(!entry.Remote)
        {
            if(TvLibrary.Bookmark(entry.Job.Id,true))saved.Add(entry.Job.Id);else saved.Remove(entry.Job.Id);
            if(shelfFilter.SelectedIndex==7)RenderShelf();else if(showing==entry)DescribeEntry(entry);
            return;
        }
        var request=WatchRequest(entry);
        string id=entry.Watch?entry.Job.Id:TheaterCatalog.WatchKey(request);
        if(shelfData.WatchTitles.TryGetValue(id,out var current))
            TheaterCatalog.RemoveWatchTitle(new(id,current.View.Revision,true));
        else if(entry.Watch){LoadShelf();return;}
        else
        {
            var review=TheaterCatalog.PreviewWatchTitle(request);
            TheaterCatalog.SaveWatchTitle(request with{Revision=review.Revision,Confirm=true},entry.Card,entry.Format);
        }
        LoadShelf();
    }

    private void IncludeWatchTitles(List<Entry> items)
    {
        foreach(var watch in shelfData.WatchTitles.Values)
        {
            var view=watch.View;
            var hit=new SearchHit(view.Title,"Merkliste","metadata","metadata:"+view.Id,ContentCategory:view.Section)
                {Media=watch.Format,CatalogDetails=watch.Card};
            AddHit(view.Id,hit,items);
            var entry=items[^1];
            items[^1]=entry with{Job=entry.Job with{Id=view.Id,Status="Merkliste"}};
        }
    }
}
