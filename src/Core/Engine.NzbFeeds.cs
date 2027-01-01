namespace MultiTunnelDL.Core;

public sealed partial class Engine
{
    private Task? feedWork;
    private readonly Dictionary<string,CancellationTokenSource> activeFeeds=new();
    private DateTimeOffset nextFeedRetry;

    public NzbFeedRecord[] DesktopNzbFeeds()
    {
        lock(gate)return state.NzbFeeds.Select(r=>r with {Seen=[]}).ToArray();
    }
    public NzbFeedStatus[] NzbFeedStatuses()
    {
        lock(gate)return state.NzbFeeds.Select(r=>r.Status).ToArray();
    }
    public static NzbFeedStatus[] SavedNzbFeedStatuses()=>Storage.Read().NzbFeeds.Select(r=>r.Status).ToArray();

    private (Service Provider,Uri Address) FeedEndpoint(NzbFeedOptions o)
    {
        if(o.Indexer.Length==0)return (new(o.Name,"newznab",o.Url,"",""),NzbFeedRules.Address(o.Url));
        var source=state.Services.FirstOrDefault(s=>s.Kind=="newznab" && s.Name==o.Indexer)
            ??throw new FormatException(I18n.Diagnostic("The registered NZB indexer is missing.", "1bd566fc6a7d"));
        source=ResolveProwlarrIndexer(state,source)??throw new FormatException(I18n.Diagnostic("The associated Prowlarr service is not available.", "cd00666a0584"));
        return (source,NzbFeedRules.Address(source.Url));
    }

    private Profile FeedProfile(string expected)
    {
        if(state.NewsServer is not { } primary || primary.RouteId==DirectRoute || primary.RouteId!=expected ||
           state.Profiles.Find(p=>p.Id==primary.RouteId && SupportsNews(p) && p.Enabled) is not {} profile)
            throw new FormatException(I18n.Diagnostic("Please check the protected tunnel of the Usenet main server and resave the rule.", "c6a0f283252b"));
        return profile;
    }

    private static string FeedRouteStamp(Profile? p) =>
        p==null?"":NzbFeedRules.Stamp(p.Id+"\n"+p.Type+"\n"+p.Data);

    // Recheck under the same gate as the transport lease. The rule can be replaced while waiting for rate limits.
    private void CheckFeedConnection(NzbFeedRecord rule,Profile? selected)
    {
        if(selected==null || !state.NzbFeeds.Any(r=>ReferenceEquals(rule,r)) ||
            !ReferenceEquals(selected,FeedProfile(rule.Route)) || FeedRouteStamp(selected)!=rule.RouteStamp)
            throw new IOException(I18n.Diagnostic("Feed or Usenet tunnel has changed before the connection was established.", "00fba762c1bd"));
    }

    internal void SimulateFeedSelection(string id)
    {
        if(!offlineFixture || !OfflineTestGuard.Active)throw new InvalidOperationException(I18n.Diagnostic("Only in offline testing.", "3c7f86762453"));
        lock(gate)
        {
            var rule=state.NzbFeeds.Single(r=>r.Status.Id==id);
            var selected=DownloadCandidates(includeNewsLauncher:true).FirstOrDefault(p=>p?.Id==rule.Route);
            CheckFeedConnection(rule,selected);
        }
    }

    public NzbFeedStatus SaveNzbFeed(NzbFeedOptions options,string? id=null)
    {
        var o=NzbFeedRules.Validate(options);
        lock(gate)
        {
            var records=state.NzbFeeds;
            var old=id==null?null:records.Find(r=>r.Status.Id==id)??throw new FormatException(I18n.Diagnostic("Unknown feed rule.", "8d46d6f85d1c"));
            if(records.Any(r=>r.Status.Id!=id && r.Settings.Name.Equals(o.Name,StringComparison.OrdinalIgnoreCase)))
                throw new FormatException(I18n.Diagnostic("The rule name is already assigned.", "6d6468620bbc"));
            if(old==null && records.Count>=32)throw new FormatException(I18n.Diagnostic("Up to 32 NZB feeds are possible.", "ba9a8a24e129"));
            var route=state.NewsServer?.RouteId??"";
            if(o.Enabled)FeedProfile(route);
            var stamp=NzbFeedRules.Stamp(FeedEndpoint(o).Address.AbsoluteUri);
            var keep=old!=null && NzbFeedRules.RetainHistory(old,o,stamp);
            var status=keep?old!.Status with {Minutes=o.Minutes,Enabled=o.Enabled} :
                new NzbFeedStatus(id??Guid.NewGuid().ToString("N")[..16],o.Enabled,o.Minutes,false,null,0,0,0,null,
                    old?.SourceStamp==stamp?old.Status.RetryAfter:null);
            var next=new NzbFeedRecord(o,route,stamp,status,keep?old!.Seen:[],
                FeedRouteStamp(state.Profiles.Find(p=>p.Id==route)));
            ReplaceFeed(old,next);
            return status;
        }
    }

    public bool StopNzbFeed(string id,bool remove=false)
    {
        lock(gate)
        {
            var before=state.NzbFeeds.Find(r=>r.Status.Id==id);
            if(before==null)return false;
            ReplaceFeed(before,remove?null:before with {
                Settings=before.Settings with {Enabled=false},Status=before.Status with {Enabled=false}});
            return true;
        }
    }

    private void ReplaceFeed(NzbFeedRecord? before,NzbFeedRecord? after,bool cancel=true)
    {
        var old=state.NzbFeeds;
        var next=new List<NzbFeedRecord>(old);
        if(before==null)next.Add(after!);
        else if(after==null)next.Remove(before);
        else next[next.IndexOf(before)]=after;
        state.NzbFeeds=next;
        try{Storage.Save(state);}
        catch{state.NzbFeeds=old;throw;}
        if(cancel && before!=null && activeFeeds.TryGetValue(before.Status.Id,out var work))_ = work.CancelAsync();
    }

    private async Task<SearchHit[]> FetchNzbFeed(NzbFeedRecord rule,Service source,Uri uri,CancellationToken token)
    {
        if(offlineFixture)throw new InvalidOperationException(I18n.Diagnostic("No feed retrieval in offline mode.", "0c515adda6e1"));
        OfflineTestGuard.RequireLive();
        return await WithIndexerLimit(source,uri,()=>ThroughService(uri,async(http,_,ct)=>
        {
            using var filter=UseDomainFilter(DomainFilterUse.News);
            if(rule.Settings.Indexer.Length!=0)
                return await Services.Search(source,http,rule.Settings.Include,ct);
            using var request=new HttpRequestMessage(HttpMethod.Get,uri);
            request.Options.Set(Transport.NoRedirect,true);
            using var response=await http.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,ct);
            return Services.ParseFeed(await Services.NewznabBody(response,ct),source,uri);
        },token,rule.Route,jobRoute:true,newsFeed:rule),token);
    }

    internal static async Task<DownloadDraft[]> FeedDownloads(NzbFeedOptions o,NzbFeedBatch batch,CancellationToken token)
    {
        var drafts=new List<DownloadDraft>();
        foreach(var hit in batch.Pending)
        {
            token.ThrowIfCancellationRequested();
            var draft=await PrepareDownload(new DownloadInput(hit.Link,Kind:"nzb"),token);
            if(draft.Kind!="usenet")throw new FormatException(I18n.Diagnostic("No native Usenet job.", "b37f116455c4"));
            if(o.Category.Length!=0)draft.SetInferredCategory(o.Category,"manual");
            else if(o.CategoryFromFeed && hit.ContentCategory!=null)draft.SetInferredCategory(hit.Category,"search-result");
            draft.Job.SearchSource=o.Indexer.Length>0?o.Indexer:o.Name;
            drafts.Add(draft);
        }
        return drafts.ToArray();
    }

    public Task<NzbFeedPreview> PreviewNzbFeed(string id,CancellationToken token)
    {
        lock(gate)
        {
            var record=state.NzbFeeds.Find(feed=>feed.Status.Id==id)??throw new FormatException(I18n.Diagnostic("Unknown rule.", "e6266f31acb4"));
            return RunNzbFeed(record,true,token);
        }
    }

    internal Task<NzbFeedPreview> SimulateNzbFeed(string id,bool preview,Func<CancellationToken,Task<SearchHit[]>> response,
        CancellationToken token=default)
    {
        if(!offlineFixture || !OfflineTestGuard.Active)throw new InvalidOperationException(I18n.Diagnostic("Only in the sealed offline test.", "61be86582270"));
        lock(gate)return RunNzbFeed(state.NzbFeeds.Single(r=>r.Status.Id==id),preview,token,response);
    }

    private async Task<NzbFeedPreview> RunNzbFeed(NzbFeedRecord rule,bool preview,CancellationToken token,
        Func<CancellationToken,Task<SearchHit[]>>? offline=null)
    {
        string id=rule.Status.Id;
        using var operation=CancellationTokenSource.CreateLinkedTokenSource(token,lifetime.Token);
        bool Current()=>state.NzbFeeds.Any(feed=>ReferenceEquals(feed,rule));
        lock(gate)
        {
            if(!Current()||!preview&&!rule.Status.Enabled)throw new IOException(I18n.Diagnostic("The rule has changed.", "0e4072f39754"));
            if(rule.Status.RetryAfter>DateTimeOffset.UtcNow)throw new IOException(I18n.Diagnostic("The wait time of the provider is still running.", "f28f3eff5d97"));
            if(!activeFeeds.TryAdd(id,operation))throw new IOException(I18n.Diagnostic("A call for this rule is already underway.", "0b251f97aa11"));
        }
        try
        {
            Service provider;
            Profile profile;
            Uri uri;
            lock(gate)
            {
                var clean=NzbFeedRules.Validate(rule.Settings);
                (provider,uri)=FeedEndpoint(clean);
                if(rule.SourceStamp!=NzbFeedRules.Stamp(uri.AbsoluteUri))throw new FormatException(I18n.Diagnostic("Changed address.", "179926145f9b"));
                profile=FeedProfile(rule.Route);
                if(FeedRouteStamp(profile)!=rule.RouteStamp)throw new FormatException(I18n.Diagnostic("Modified tunnel.", "cd083688b8f6"));
            }
            var hits=offline==null?await FetchNzbFeed(rule,provider,uri,operation.Token):await offline(operation.Token);
            var batch=NzbFeedRules.Select(rule,hits,uri);
            var drafts=preview?[]:await FeedDownloads(rule.Settings,batch,operation.Token);
            lock(gate)
            {
                operation.Token.ThrowIfCancellationRequested();
                if(!Current()||!ReferenceEquals(profile,FeedProfile(rule.Route))||FeedRouteStamp(profile)!=rule.RouteStamp||
                    rule.Settings.Indexer.Length>0 && !state.Services.Any(s=>ReferenceEquals(provider,s)))
                    throw new IOException(I18n.Diagnostic("The rule or connection has been changed.", "7f2e16ba88fc"));
                if(!preview)
                {
                    int added=0;
                    if(drafts.Length!=0)
                    {
                        var options=rule.Settings;
                        var before=state.Jobs.Count;
                        QueuePreparedDownloads(drafts,Enumerable.Repeat<string?>(rule.Route,drafts.Length).ToArray(),
                            new(Package:options.Name,Priority:options.Priority,StartPaused:options.PauseNew,UseRules:false));
                        added=state.Jobs.Count-before;
                    }
                    ReplaceFeed(rule,NzbFeedRules.Success(rule,batch,added,DateTimeOffset.UtcNow),false);
                }
            }
            return new(batch.Matched.Length,batch.Ignored,batch.Pending.Length,batch.Matched.Take(30).Select(x=>x.Title).ToArray());
        }
        catch(Exception e)when(e is IOException or FormatException or HttpRequestException or System.Xml.XmlException or
                 OperationCanceledException or InvalidOperationException or ArgumentException or UnauthorizedAccessException)
        {
            operation.Token.ThrowIfCancellationRequested();
            var info=(e as NzbIndexerException)?.Failure;
            var problem=info?.HttpStatus is {} http?$"Indexer reports HTTP {http}.":e switch {
                OperationCanceledException=>"Time limit reached.",
                FormatException=>"Check feed, filter, data format or protected route.",
                _=>"Failed retrieval or delivery. Check indexer, tunnel and feed."};
            lock(gate)
            {
                if(Current() && (!preview || info?.RetryAt!=null))
                    ReplaceFeed(rule,rule with { Status=rule.Status with {Checked=preview?rule.Status.Checked:DateTimeOffset.UtcNow,
                        Added=0,Problem=problem,RetryAfter=info?.RetryAt} },false);
            }
            throw new IOException(problem,offlineFixture?e:null);
        }
        finally{lock(gate)activeFeeds.Remove(id);}
    }

    private void ScheduleNzbFeeds()
    {
        if(feedWork?.IsCompleted==false || nextFeedRetry>DateTimeOffset.UtcNow)return;
        var rule=state.NzbFeeds.FirstOrDefault(r=>NzbFeedRules.Due(r.Status,DateTimeOffset.UtcNow) &&
            !activeFeeds.ContainsKey(r.Status.Id));
        if(rule==null)return;
        feedWork=Task.Run(async ()=>
        {
            try { await RunNzbFeed(rule,false,lifetime.Token); }
            catch(Exception e) when(e is IOException or FormatException or OperationCanceledException or UnauthorizedAccessException)
            { lock(gate) nextFeedRetry=DateTimeOffset.UtcNow.AddSeconds(30); }
        });
    }
}
