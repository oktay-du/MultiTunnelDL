namespace MultiTunnelDL.Core;

public sealed record HomeMediaSearchRequest(string[]? DlnaLibraries,string[]? MusicLibraries,string Query,int Count=32,bool Confirm=false);
public sealed record MusicLibrarySearchResult(string Id,string Name,string Kind,PrivateMediaView[] Pages,bool More=false,string? Issue=null);
public sealed record HomeMediaSearchResult(DlnaSearchResult[] Dlna,MusicLibrarySearchResult[] Music);

public sealed partial class Engine
{
    public async Task<HomeMediaSearchResult> SearchHomeMedia(HomeMediaSearchRequest request,CancellationToken token)
    {
        TvLibrary.Require();
        string query=request.Query?.Trim()??"";
        string[] dlna=request.DlnaLibraries??[],music=request.MusicLibraries??[];
        if(offlineFixture||!request.Confirm||dlna.Length+music.Length==0||dlna.Length>64||music.Length>64||
            dlna.Distinct(StringComparer.Ordinal).Count()!=dlna.Length||music.Distinct(StringComparer.Ordinal).Count()!=music.Length||
            query.Length is <1 or >192||query.Any(char.IsControl)||request.Count is <1 or >64)
            throw new FormatException(I18n.Diagnostic("The selected home network libraries and a search text confirm.", "ec04d8140c24"));
        PrivateMediaProfile[] profiles;string root=Storage.Root;
        lock(gate)profiles=music.Select(id=>state.PrivateMediaProfiles.SingleOrDefault(item=>item.Id==id&&item.Kind is ("mpd" or "daap" or "lms"))??
            throw new FormatException(I18n.Diagnostic("A selected music library is missing.", "1db1b9866ed2"))).ToArray();
        var dlnaTask=dlna.Length==0?Task.FromResult(Array.Empty<DlnaSearchResult>()):
            SearchDlnaLibraries(new(dlna,query,request.Count,true),token);
        var musicTask=SearchMusicLibraries(profiles,root,query,request.Count,token);
        await Task.WhenAll(dlnaTask,musicTask).ConfigureAwait(false);
        return new(await dlnaTask.ConfigureAwait(false),await musicTask.ConfigureAwait(false));
    }

    private async Task<MusicLibrarySearchResult[]> SearchMusicLibraries(PrivateMediaProfile[] profiles,string root,string query,int count,CancellationToken token)
    {
        using var overall=CancellationTokenSource.CreateLinkedTokenSource(token,lifetime.Token);overall.CancelAfter(TimeSpan.FromMinutes(4));
        using var parallel=new SemaphoreSlim(4,4);
        async Task<MusicLibrarySearchResult> SearchOne(PrivateMediaProfile profile)
        {
            var pages=new List<PrivateMediaView>();bool more=false,entered=false;
            bool Allowed()=>PrivateMediaAllowed(root,profile,false);
            MusicLibrarySearchResult Result(string? issue=null)=>Allowed()
                ?new(profile.Id,profile.Name,profile.Kind,pages.ToArray(),more,issue)
                :new(profile.Id,profile.Name,profile.Kind,[],false,"The media profile was revoked.");
            try
            {
                await parallel.WaitAsync(overall.Token).ConfigureAwait(false);entered=true;
                using var timeout=CancellationTokenSource.CreateLinkedTokenSource(overall.Token);timeout.CancelAfter(TimeSpan.FromSeconds(65));
                int matches=0;
                async Task<PrivateMediaView> Fetch(string? path,bool retain)
                {
                    var request=new PrivateMediaBrowseRequest(profile.Id,path,query,true){SearchLimit=profile.Kind=="mpd"?count+1:null};
                    var view=await ReadPrivateMedia(profile,request,Allowed,timeout.Token).ConfigureAwait(false);
                    if(retain)
                    {
                        string kind=profile.Kind switch{"daap"=>"track","lms"=>"lms-track",_=>"file"};
                        var selected=view.Rows.Where(row=>row.Type==kind).Take(count-matches).ToArray();
                        if(selected.Length>0)
                        {
                            var reviewed=RememberPrivateMedia(root,profile,request,view);
                            pages.Add(reviewed with{Rows=selected});matches+=selected.Length;
                        }
                        if(view.Rows.Count(row=>row.Type==kind)>selected.Length||
                            request.SearchLimit is int limit&&view.Rows.Length>=limit)more=true;
                    }
                    return view;
                }
                if(profile.Kind=="mpd")_=await Fetch(null,true).ConfigureAwait(false);
                else if(profile.Kind=="lms")
                {
                    var page=await Fetch("player/library/titles/-/0",true).ConfigureAwait(false);
                    more|=page.Rows.Any(row=>row.Type=="lms-page"&&row.Id=="page:next");
                }
                else
                {
                    var databases=await Fetch(null,false).ConfigureAwait(false);
                    var pending=new Queue<string>(databases.Rows.Where(row=>row.Type=="database"&&row.Detail!=null).Select(row=>row.Detail!));
                    var visited=new HashSet<string>(StringComparer.Ordinal);
                    int examined=0;
                    while(examined<4&&matches<count&&pending.TryDequeue(out var path))
                    {
                        if(!visited.Add(path))continue;
                        var page=await Fetch(path,true).ConfigureAwait(false);examined++;
                        foreach(var next in page.Rows.Where(row=>row.Type=="page"&&row.Detail!=null))pending.Enqueue(next.Detail!);
                    }
                    more|=pending.Count>0||matches>=count;
                }
                return Result();
            }
            catch(OperationCanceledException)when(!token.IsCancellationRequested&&!lifetime.IsCancellationRequested)
            {more=true;return Result("The time limit of the library is reached.");}
            catch(Exception error)when(error is IOException or HttpRequestException or FormatException or System.Net.Sockets.SocketException)
            {return Result(TvLibrary.Title(error.Message,180));}
            finally{if(entered)parallel.Release();}
        }
        return await Task.WhenAll(profiles.Select(SearchOne)).ConfigureAwait(false);
    }
}
