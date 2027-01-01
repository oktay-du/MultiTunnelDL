namespace MultiTunnelDL.Core;

public sealed record TvSourcePolicy(string Id,bool Enabled,string? Route,int Hours,bool OnStartup,bool PauseMetered,
    int MaximumCacheMiB,DateTimeOffset? RetryAfter,string Revision);
public sealed record TvSourcePolicyChange(string Id,bool Enabled,string? Route=null,int Hours=0,bool OnStartup=false,
    bool PauseMetered=false,int MaximumCacheMiB=128,string? Revision=null,bool Confirm=false);
public sealed record TvSourceRefreshRequest(string Id,string Route,bool CompareOnly=false,string? Revision=null,bool Confirm=false);
public sealed record TvSourceRefreshReview(string Id,string Name,string Route,bool CompareOnly,DateTimeOffset? Updated,
    int Count,string Revision);

public static partial class TvLibrary
{
    private static TvSourcePolicy ReviewSourcePolicy(TvConfig config,string id)
    {
        var source=Resolve(config,id);
        var auto=config.AutoUpdates.GetValueOrDefault(id);
        bool enabled=config.Enabled.Contains(id);
        DateTimeOffset? retry=config.Retry.TryGetValue(id,out var until)?until:null;
        string revision=RuleRevision(new{Profile=Storage.Root,Source=source,Enabled=enabled,Policy=auto});
        return new(id,enabled,string.IsNullOrEmpty(auto?.Route)?null:auto.Route,auto?.Hours??0,auto?.OnStartup??false,
            auto?.PauseMetered??false,auto?.MaximumCacheMiB??128,retry,revision);
    }

    public static TvSourcePolicy SourcePolicy(string id)
    {
        lock(Gate)return ReviewSourcePolicy(Read(),id);
    }
    internal static TvSourcePolicy ApplySourcePolicy(TvSourcePolicyChange change)
    {
        lock(Gate)
        {
            var config=Read();
            var source=Resolve(config,change.Id);
            var current=ReviewSourcePolicy(config,change.Id);
            if(!change.Confirm || change.Revision!=current.Revision)
                throw new FormatException(I18n.Diagnostic("Retrieve and confirm the stored source.", "6b8ebde83396"));
            bool automatic=change.Hours>0 || change.OnStartup;
            if(change.Hours is not (0 or 6 or 12 or 24 or 48) || change.MaximumCacheMiB is <8 or >128 ||
                automatic && (source.Local || string.IsNullOrWhiteSpace(change.Route) || change.Route=="direct"))
                throw new FormatException(I18n.Diagnostic("Check the update interval, memory limit and tunnel.", "ca7a74396697"));
            if(change.Enabled)config.Enabled.Add(change.Id);else config.Enabled.Remove(change.Id);
            if(!source.Local)config.AutoUpdates[change.Id]=new(automatic?change.Route!:"",change.Hours,
                change.OnStartup,change.PauseMetered,change.MaximumCacheMiB);
            Save(config);
            return ReviewSourcePolicy(config,change.Id);
        }
    }
    internal static (TvSourceRefreshReview Review,TvDefinition Source) PrepareSourceRefresh(TvSourceRefreshRequest request)
    {
        lock(Gate)return PrepareSourceRefresh(Read(),request);
    }
    private static (TvSourceRefreshReview Review,TvDefinition Source) PrepareSourceRefresh(TvConfig config,TvSourceRefreshRequest request)
    {
        var source=Selected(config,request.Id);
        if(source.Local || !PublicList(source.Url,out _) || string.IsNullOrWhiteSpace(request.Route) || request.Route=="direct")
            throw new FormatException(I18n.Diagnostic("Select an active online list and a protected tunnel.", "53322c7a1919"));
        DateTimeOffset? updated=config.Updated.TryGetValue(source.Id,out var committed)?committed:null;
        int count=config.Counts.GetValueOrDefault(source.Id);
        string revision=RuleRevision(new{Profile=Storage.Root,Source=source,request.Route,request.CompareOnly,
            Updated=updated,Cache=RefreshCacheRevision(config,source.Id)});
        return (new(source.Id,source.Name,request.Route,request.CompareOnly,updated,count,revision),source);
    }
}

public sealed partial class Engine
{
    public TvSourcePolicy ChangeReviewedBroadcastSource(TvSourcePolicyChange change)
    {
        lock(gate)
        {
            if((change.Hours>0 || change.OnStartup) && !DownloadCandidates().Any(p=>p!=null && p.Id==change.Route &&
                p.Enabled && !p.TorrentOnly && p.Type!="tor"))
                throw new FormatException(I18n.Diagnostic("Select an available protected tunnel for the update.", "f9c70bb6f4cb"));
            return TvLibrary.ApplySourcePolicy(change);
        }
    }

    public TvSourceRefreshReview PreviewBroadcastRefresh(TvSourceRefreshRequest request)
    {
        lock(gate)
        {
            var review=TvLibrary.PrepareSourceRefresh(request).Review;
            return StampBroadcastRefresh(review);
        }
    }
    private TvSourceRefreshReview StampBroadcastRefresh(TvSourceRefreshReview review)
        =>review with{Revision=StampBroadcastRoute(review.Route,review.Revision)};
    private string StampBroadcastRoute(string route,string revision)
    {
        var profile=DownloadCandidates().FirstOrDefault(p=>p!=null && p.Id==route &&
            p.Enabled && !p.TorrentOnly && p.Type!="tor")
            ??throw new FormatException(I18n.Diagnostic("Select an available protected tunnel for the update.", "f9c70bb6f4cb"));
        return BroadcastRevision(new{Revision=revision,profile.Id,profile.Type,profile.Data});
    }

    public async Task<BroadcastRefresh> RefreshReviewedBroadcast(TvSourceRefreshRequest request,CancellationToken token)
    {
        lock(gate)
        {
            var reviewed=PreviewBroadcastRefresh(request);
            if(!request.Confirm || reviewed.Revision!=request.Revision)
                throw new FormatException(I18n.Diagnostic("Check and confirm the list retrieval.", "b04775d5a91f"));
        }
        return await RefreshBroadcastDetails(request.Id,request.Route,request.CompareOnly,token,
            approved:request).ConfigureAwait(false);
    }
}
