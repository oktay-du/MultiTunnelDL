namespace MultiTunnelDL.Core;

public sealed partial class Engine
{
    public async Task<DlnaSearchResult[]> SearchDlnaLibraries(DlnaSearchRequest request,CancellationToken token)
    {
        TvLibrary.Require();
        string query=request.Query?.Trim()??"";
        if(offlineFixture||!request.Confirm||request.Libraries==null||request.Libraries.Length is <1 or >64||
            request.Libraries.Distinct(StringComparer.Ordinal).Count()!=request.Libraries.Length||
            query.Length is <1 or >192||query.Any(char.IsControl)||request.Count is <1 or >64)
            throw new FormatException(I18n.Diagnostic("Up to 64 stored DLNA libraries and confirm a search text.", "936d845261da"));
        string root=Storage.Root;
        DlnaSavedLibrary[] sources;
        lock(gate)sources=request.Libraries.Select(id=>state.DlnaSavedLibraries.SingleOrDefault(item=>item.Id==id)??
            throw new FormatException(I18n.Diagnostic("A selected DLNA library is missing.", "6535488e56a6"))).ToArray();
        using var overall=CancellationTokenSource.CreateLinkedTokenSource(token,lifetime.Token);overall.CancelAfter(TimeSpan.FromMinutes(4));
        try{await dlnaClientActions.WaitAsync(overall.Token).ConfigureAwait(false);}
        catch(OperationCanceledException)when(!token.IsCancellationRequested&&!lifetime.IsCancellationRequested)
        {return sources.Select(item=>new DlnaSearchResult(item.Id,item.Name,null,[],true,"Time limit of library search is reached.")).ToArray();}
        try
        {
            using var parallel=new SemaphoreSlim(8,8);
            async Task<DlnaSearchResult> SearchOne(DlnaSavedLibrary saved)
            {
                bool entered=false;
                DlnaClientLibrary? library=null;
                var pages=new List<DlnaSearchPage>();bool more=false;
                DlnaSearchResult Result(string? issue=null)
                {
                    lock(gate)
                        if(Storage.Root!=root||LocalUsers.Locked||!state.DlnaSavedLibraries.Contains(saved))
                            return new(saved.Id,saved.Name,null,[],false,"The selected media library has been revoked.");
                    return new(saved.Id,saved.Name,library,pages.ToArray(),more,issue);
                }
                try
                {
                    await parallel.WaitAsync(overall.Token).ConfigureAwait(false);entered=true;
                    using var stop=CancellationTokenSource.CreateLinkedTokenSource(overall.Token);stop.CancelAfter(TimeSpan.FromSeconds(70));
                    library=await OpenDlnaLibraryCore(saved,root,stop.Token).ConfigureAwait(false);
                    bool searchable=DlnaLibraryClient.CanSearch(library.SearchFields);
                    if(searchable)
                    {
                        var page=await BrowseDlnaClientCore(new(library.Id,"0",0,request.Count,query,true),stop.Token).ConfigureAwait(false);
                        var matches=page.Items.Where(item=>!item.Container).Select(item=>item.Id).ToArray();
                        if(matches.Length>0)pages.Add(new(page,matches));
                        more=page.More;
                    }
                    else
                    {
                        // Some ContentDirectory implementations expose Browse only.
                        // Use a bounded, explicitly requested local search through
                        // their catalog; retain every result's original page revision.
                        var pending=new Queue<(string Object,int Start)>();
                        var visited=new HashSet<(string Object,int Start)>();
                        var versions=new Dictionary<string,string>(StringComparer.Ordinal);
                        var restarted=new HashSet<string>(StringComparer.Ordinal);
                        pending.Enqueue(("0",0));
                        int examined=0,matches=0;string[] words=query.Split(' ',StringSplitOptions.TrimEntries|StringSplitOptions.RemoveEmptyEntries);
                        while(examined<4&&matches<request.Count&&pending.TryDequeue(out var next))
                        {
                            if(!visited.Add(next))continue;
                            var page=await BrowseDlnaClientCore(new(library.Id,next.Object,next.Start,64,null,true,
                                versions.GetValueOrDefault(next.Object)),stop.Token).ConfigureAwait(false);
                            examined++;
                            if(page.CatalogChanged)
                            {
                                foreach(var stale in pages.Where(item=>item.Page.ObjectId==next.Object).ToArray())
                                {pages.Remove(stale);matches-=stale.Matches.Length;}
                                if(!restarted.Add(next.Object))
                                {more=true;return Result("A media folder was changed again during the search.");}
                                visited.RemoveWhere(item=>item.Object==next.Object);visited.Add((next.Object,page.Start));
                            }
                            versions[next.Object]=page.UpdateId;
                            string[] selected=page.Items.Where(item=>!item.Container&&words.All(word=>
                                new[]{item.Name,item.Artist,item.Album,item.Description,item.Genre,item.Director,item.Date}.Any(value=>value?.Contains(word,StringComparison.OrdinalIgnoreCase)==true)))
                                .Select(item=>item.Id).Take(request.Count-matches).ToArray();
                            if(selected.Length>0){pages.Add(new(page with{Items=page.Items.Where(item=>selected.Contains(item.Id,StringComparer.Ordinal)).ToArray()},selected));matches+=selected.Length;}
                            if(page.More)pending.Enqueue((next.Object,page.Start+page.Returned));
                            foreach(var child in page.Items.Where(item=>item.Container))
                                if(pending.Count<256&&!visited.Contains((child.Id,0)))pending.Enqueue((child.Id,0));
                        }
                        more=pending.Count>0||matches>=request.Count;
                    }
                    return Result();
                }
                catch(OperationCanceledException)when(!token.IsCancellationRequested&&!lifetime.IsCancellationRequested)
                {more=true;return Result("The time limit of the library is reached.");}
                catch(Exception error)when(error is IOException or HttpRequestException or FormatException or System.Net.Sockets.SocketException)
                {return Result(TvLibrary.Title(error.Message,180));}
                finally{if(entered)parallel.Release();}
            }
            return await Task.WhenAll(sources.Select(SearchOne)).ConfigureAwait(false);
        }
        finally{dlnaClientActions.Release();}
    }
}
