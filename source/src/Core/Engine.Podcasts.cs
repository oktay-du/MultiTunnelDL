namespace MultiTunnelDL.Core;

public sealed partial class Engine
{
    private Task? podcastTick;
    private DateTimeOffset nextPodcastReview;
    private readonly HashSet<(string Root,string Id)> podcastRefreshes=[];

    public static PodcastSubscriptionView[] SavedPodcastSubscriptions()=>
        PodcastFeeds.Read().Select(PodcastFeeds.View).OrderBy(feed=>feed.Name,StringComparer.CurrentCultureIgnoreCase).ToArray();
    public PodcastSubscriptionView[] PodcastSubscriptions(){lock(gate)return SavedPodcastSubscriptions();}
    private static PodcastFeed PodcastFind(string id)=>PodcastFeeds.Read().FirstOrDefault(feed=>feed.Id==id)??
        throw new FormatException(I18n.Diagnostic("Podcast subscription not found.", "1aefec2095ae"));
    internal string PodcastAddress(string id){lock(gate)return PodcastFind(id).Address;}

    private string PodcastRouteStamp(string route)
    {
        return TheaterRouteStamp(DownloadCandidates().OfType<Profile>().FirstOrDefault(profile=>profile.Id==route&&EligibleExternalProfile(profile))??
            throw new FormatException(I18n.Diagnostic("Select an available protected podcast tunnel.", "4bede098f8a2")));
    }
    private (PodcastSubscriptionReview View,PodcastFeed Draft) ReviewPodcast(PodcastSubscriptionChange request)
    {
        var all=PodcastFeeds.Read();
        var prior=request.Id==null?null:all.FirstOrDefault(feed=>feed.Id==request.Id)??
            throw new FormatException(I18n.Diagnostic("Podcast subscription not found.", "1aefec2095ae"));
        string name=TvLibrary.Title(request.Name??prior?.Name,120);
        if(name==""||request.Minutes is <15 or >1440||!PodcastFeeds.Address(request.Address??prior?.Address,out var address))
            throw new FormatException(I18n.Diagnostic("Specify name, public HTTPS feed address and interval between 15 and 1440 minutes.", "eb9685871e6c"));
        if(prior==null&&all.Length>=PodcastFeeds.MaximumFeeds||all.Any(feed=>feed.Id!=prior?.Id&&feed.Address==address.AbsoluteUri))
            throw new FormatException(I18n.Diagnostic("This subscription already exists or the maximum number has been reached.", "f6c0baf0d2d7"));
        string stamp=PodcastRouteStamp(request.Route);
        bool preserve=prior?.Address==address.AbsoluteUri;
        var draft=new PodcastFeed(prior?.Id??"",name,address.AbsoluteUri,request.Route,request.Automatic,request.Minutes,"",
            preserve?prior!.Episodes:[],preserve?prior!.Checked:null,preserve?prior!.RetryAt:null,preserve?prior!.Status:null,
            preserve?prior!.Cache:null);
        string revision=BroadcastRevision(new{Profile=Storage.Root,Previous=prior?.Revision,draft.Name,draft.Address,draft.Route,
            draft.Automatic,draft.Minutes,Stamp=stamp});
        return (new(revision,name,address.IdnHost,request.Route,request.Automatic,request.Minutes,prior!=null),draft);
    }
    public PodcastSubscriptionReview PreviewPodcastSubscription(PodcastSubscriptionChange request)
    {lock(gate)return ReviewPodcast(request).View;}
    public PodcastSubscriptionView SavePodcastSubscription(PodcastSubscriptionChange request)
    {
        lock(gate)
        {
            var reviewed=ReviewPodcast(request);
            if(!request.Confirm||request.Revision!=reviewed.View.Revision)
                throw new FormatException(I18n.Diagnostic("Re-check and confirm the podcast subscription.", "e6e0433356b9"));
            var draft=reviewed.Draft with{Id=request.Id??Guid.NewGuid().ToString("N"),Revision=Guid.NewGuid().ToString("N")};
            PodcastFeeds.Save([..PodcastFeeds.Read().Where(feed=>feed.Id!=draft.Id),draft]);
            return PodcastFeeds.View(draft);
        }
    }
    public bool RemovePodcastSubscription(PodcastRefreshRequest request)
    {
        lock(gate)
        {
            var feed=PodcastFind(request.Id);
            if(!request.Confirm||request.Revision!=feed.Revision)throw new FormatException(I18n.Diagnostic("Re-confirm the subscription removal.", "02f6616be77b"));
            PodcastFeeds.Save(PodcastFeeds.Read().Where(item=>item.Id!=feed.Id).ToArray());
            return true;
        }
    }

    private (PodcastImportReview View,(string Id,string Name,string Address)[] Candidates) ReviewPodcastImport(PodcastImportRequest request)
    {
        string stamp=PodcastRouteStamp(request.Route);
        var candidates=PodcastFeeds.Import(request.File);
        var existing=PodcastFeeds.Read().Select(feed=>feed.Address).ToHashSet(StringComparer.Ordinal);
        string revision=BroadcastRevision(new{Root=Storage.Root,request.Route,Stamp=stamp,Candidates=candidates.Select(item=>
            new{item.Id,item.Name,item.Address,Existing=existing.Contains(item.Address)}).ToArray()});
        return (new(revision,candidates.Select(item=>new PodcastImportEntry(item.Id,item.Name,new Uri(item.Address).IdnHost,
            existing.Contains(item.Address))).ToArray()),candidates);
    }
    public PodcastImportReview PreviewPodcastImport(PodcastImportRequest request)
    {lock(gate)return ReviewPodcastImport(request).View;}
    public PodcastSubscriptionView[] ApplyPodcastImport(PodcastImportRequest request)
    {
        lock(gate)
        {
            var reviewed=ReviewPodcastImport(request);
            if(!request.Confirm||request.Revision!=reviewed.View.Revision||request.Selected is not {Length:>0} ids||
                ids.Length>PodcastFeeds.MaximumFeeds||ids.Distinct(StringComparer.Ordinal).Count()!=ids.Length||
                ids.Any(id=>!reviewed.View.Feeds.Any(feed=>feed.Id==id&&!feed.Existing)))
                throw new FormatException(I18n.Diagnostic("Re-check and confirm the selected OPML subscriptions.", "47933ebed9d9"));
            var existing=PodcastFeeds.Read();
            if(existing.Length+ids.Length>PodcastFeeds.MaximumFeeds)throw new FormatException(I18n.Diagnostic("Too many podcast subscriptions.", "323986d36ef5"));
            var imported=reviewed.Candidates.Where(candidate=>ids.Contains(candidate.Id,StringComparer.Ordinal)).Select(candidate=>
                new PodcastFeed(Guid.NewGuid().ToString("N"),candidate.Name,candidate.Address,request.Route,false,60,Guid.NewGuid().ToString("N"),[])).ToArray();
            PodcastFeeds.Save([..existing,..imported]);
            return imported.Select(PodcastFeeds.View).ToArray();
        }
    }

    public async Task<PodcastSubscriptionView> RefreshPodcast(PodcastRefreshRequest request,CancellationToken token)
    {
        string root,stamp;
        PodcastFeed feed;
        lock(gate)
        {
            root=Storage.Root;feed=PodcastFind(request.Id);
            if(!request.Confirm||request.Revision!=feed.Revision)throw new FormatException(I18n.Diagnostic("Re-confirm the feed for retrieval.", "71aedf8e5a1f"));
            if(feed.RetryAt>DateTimeOffset.UtcNow)throw new FormatException(I18n.Diagnostic("The feed has reported a waiting period.", "f60d3a56e4d1"));
            stamp=PodcastRouteStamp(feed.Route);
            if(!podcastRefreshes.Add((root,feed.Id)))throw new FormatException(I18n.Diagnostic("The podcast feed is already being updated.", "0addf00d5d95"));
        }
        DateTimeOffset? retry=null;
        PodcastFeed result=feed;
        try
        {
          try
          {
            RequireNetworkAction("https","fetch");
            var response=await ThroughService<BroadcastResponse>(new Uri(feed.Address),(_,_,_)=>throw new IOException(),
                token,feed.Route,TimeSpan.FromSeconds(30),jobRoute:true,
                captureConfiguration:(profile,_)=>{
                    if(profile==null||!EligibleExternalProfile(profile)||profile.Id!=feed.Route||TheaterRouteStamp(profile)!=stamp)
                        throw new IOException(I18n.Diagnostic("The selected podcast tunnel has been changed.", "388cc3eb6ee3"));
                },
                protectedOperation:(transport,ct)=>BroadcastRead(transport.Client,new Uri(feed.Address),PodcastFeeds.MaximumDocument,ct,
                    defer:when=>retry=when,revision:feed.Cache)).ConfigureAwait(false);
            var episodes=response.Unchanged?feed.Episodes:PodcastFeeds.Parse(response.Bytes,response.Address);
            result=feed with{Episodes=episodes,Cache=response.Revision,Checked=DateTimeOffset.UtcNow,RetryAt=null,
                Status=response.Unchanged?"unchanged":"aktualisiert"};
          }
          catch(Exception error)when(!token.IsCancellationRequested&&error is (IOException or FormatException or UnauthorizedAccessException or
            OperationCanceledException or HttpRequestException or System.Xml.XmlException))
          {
            result=feed with{Checked=DateTimeOffset.UtcNow,RetryAt=retry??DateTimeOffset.UtcNow.AddMinutes(5),
                Status=retry!=null?"Provider’s waiting time":error is OperationCanceledException?"Timeout":"Feed not available"};
          }
          token.ThrowIfCancellationRequested();
          lock(gate)
          {
            TvLibrary.Require(root);
            var feeds=PodcastFeeds.Read();
            if(feeds.FirstOrDefault(item=>item.Id==feed.Id)?.Revision!=feed.Revision||PodcastRouteStamp(feed.Route)!=stamp)
                throw new IOException(I18n.Diagnostic("Podcast settings were changed during the call.", "e7935f3296d6"));
            result=result with{Revision=Guid.NewGuid().ToString("N")};
            PodcastFeeds.Save(feeds.Select(item=>item.Id==result.Id?result:item).ToArray());
            return PodcastFeeds.View(result);
          }
        }
        finally{lock(gate)podcastRefreshes.Remove((root,feed.Id));}
    }

    private static string PodcastMediaKey(string feed,string episode,string media)=>"podcast:"+feed+":"+episode+":"+media;
    private static DownloadItem? PodcastJob(State state,TheaterData catalog,PodcastFeed feed,PodcastEpisode episode,PodcastMedia? selected=null)
    {
        var keys=(selected==null?episode.Media:[selected]).Select(media=>PodcastMediaKey(feed.Id,episode.Id,media.Id)).ToHashSet(StringComparer.Ordinal);
        var addresses=(selected==null?episode.Media:[selected]).Select(media=>media.Address).ToHashSet(StringComparer.Ordinal);
        return state.Jobs.FirstOrDefault(job=>catalog.Cards.GetValueOrDefault(job.Id)?.Identifier is {} identifier&&keys.Contains(identifier)||
            job.ContentCategory==ContentCategories.Podcasts&&addresses.Contains(job.Url));
    }
    private static PodcastEpisodeView[] PodcastEpisodes(State state,string feedId)
    {
        var feed=PodcastFind(feedId);
        var catalog=TheaterCatalog.Snapshot();
        return feed.Episodes.Select(episode=>{
            var job=PodcastJob(state,catalog,feed,episode);
            return new PodcastEpisodeView(episode.Id,episode.Title,episode.Description,episode.Published,episode.Seconds,
                episode.Language,episode.Author,episode.Media.Select(media=>media.View).ToArray(),job?.Id,job?.Status);
        }).ToArray();
    }
    public static PodcastEpisodeView[] SavedPodcastEpisodes(string feedId)=>PodcastEpisodes(Storage.Read(),feedId);
    public PodcastEpisodeView[] PodcastEpisodes(string feedId){lock(gate)return PodcastEpisodes(state,feedId);}

    private (PodcastDownloadReview View,PodcastFeed Feed,PodcastEpisode Episode,PodcastMedia Media) ReviewPodcastDownload(PodcastDownloadRequest request)
    {
        var feed=PodcastFind(request.Feed);
        var episode=feed.Episodes.FirstOrDefault(item=>item.Id==request.Episode)??
            throw new FormatException(I18n.Diagnostic("Podcast episode not found.", "9c8f6a1acea4"));
        var media=episode.Media.FirstOrDefault(item=>item.Id==request.Media)??
            throw new FormatException(I18n.Diagnostic("Podcast media version not found.", "0de692b04ccb"));
        if(!PodcastFeeds.Address(media.Address,out _))throw new FormatException(I18n.Diagnostic("Invalid media address.", "8e622429e4ba"));
        string stamp=PodcastRouteStamp(feed.Route);
        var existing=PodcastJob(state,TheaterCatalog.Snapshot(),feed,episode,media);
        string revision=BroadcastRevision(new{Profile=Storage.Root,feed.Revision,feed.Route,RouteStamp=stamp,episode.Id,
            Media=media,Existing=existing?.Id});
        return (new(revision,feed.Id,episode.Id,media.Id,episode.Title,feed.Route,media.Type,media.Bytes,existing?.Id),feed,episode,media);
    }
    public PodcastDownloadReview PreviewPodcastDownload(PodcastDownloadRequest request)
    {lock(gate)return ReviewPodcastDownload(request).View;}
    public async Task<string> QueuePodcastDownload(PodcastDownloadRequest request,CancellationToken token)
    {
        (PodcastDownloadReview View,PodcastFeed Feed,PodcastEpisode Episode,PodcastMedia Media) reviewed;
        string root;
        lock(gate)
        {
            root=Storage.Root;reviewed=ReviewPodcastDownload(request);
            if(!request.Confirm||request.Revision!=reviewed.View.Revision)
                throw new FormatException(I18n.Diagnostic("Re-check and confirm podcast download.", "922019928265"));
            if(reviewed.View.ExistingDownload is {} id)return id;
        }
        var hit=new SearchHit(reviewed.Episode.Title,reviewed.Feed.Name,"http",reviewed.Media.Address,reviewed.Media.Bytes,
            ContentCategory:ContentCategories.Podcasts){DirectIntake=true,
            Media=new SearchMedia(Languages:reviewed.Episode.Language is {Length:>0} language?[language]:null)
                {Artist=reviewed.Episode.Author,Album=reviewed.Feed.Name}};
        var drafts=await PrepareSearchHit(hit,token).ConfigureAwait(false);
        if(drafts.Length!=1)throw new FormatException(I18n.Diagnostic("Podcast media version is not clear.", "0c37d72e79cb"));
        drafts[0].Job.PublicMovie=true;drafts[0].Job.AutoAccountEligible=false;
        token.ThrowIfCancellationRequested();
        lock(gate)
        {
            TvLibrary.Require(root);
            var current=ReviewPodcastDownload(request);
            if(current.View.ExistingDownload is {} existing)return existing;
            if(current.View.Revision!=reviewed.View.Revision)throw new IOException(I18n.Diagnostic("The podcast subscription has been changed.", "26f4cf1c8484"));
            var result=PlanOrQueueDownloads(drafts,[reviewed.Feed.Route],new(StartPaused:false),false,null,preview:false);
            string id=result.Receipts.Single().TaskId;
            var card=new FilmCard(Title:reviewed.Episode.Title,Plot:reviewed.Episode.Description,
                Duration:checked((reviewed.Episode.Seconds??0)*1000),Section:ContentCategories.Podcasts,Collection:reviewed.Feed.Name,
                Credit:reviewed.Feed.Name,Identifier:PodcastMediaKey(reviewed.Feed.Id,reviewed.Episode.Id,reviewed.Media.Id),
                SourceKey:TheaterCatalog.HitKey(hit),Publisher:reviewed.Episode.Author??"");
            TheaterCatalog.BindSource(id,card);
            return id;
        }
    }

    private void SchedulePodcastFeeds()
    {
        if(podcastTick?.IsCompleted==false)return;
        var now=DateTimeOffset.UtcNow;
        if(now<nextPodcastReview)return;
        nextPodcastReview=now.AddSeconds(30);
        PodcastFeed? feed;
        try
        {
            feed=PodcastFeeds.Read().FirstOrDefault(item=>item.Automatic&&!podcastRefreshes.Contains((Storage.Root,item.Id))&&
                (item.Checked==null||item.Checked.Value.AddMinutes(item.Minutes)<=now)&&
                (item.RetryAt==null||item.RetryAt<=now));
        }
        catch(Exception error)when(error is IOException or FormatException or UnauthorizedAccessException or System.Text.Json.JsonException){return;}
        if(feed==null)return;
        podcastTick=Task.Run(async()=>{
            try{await RefreshPodcast(new(feed.Id,feed.Revision,true),lifetime.Token).ConfigureAwait(false);}
            catch(Exception error)when(error is IOException or FormatException or UnauthorizedAccessException or OperationCanceledException)
            {
                if(!lifetime.IsCancellationRequested)
                    await Task.Delay(TimeSpan.FromMinutes(1),lifetime.Token).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            }
        });
    }
}
