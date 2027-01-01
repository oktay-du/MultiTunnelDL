namespace MultiTunnelDL.Core;

public sealed record TvSourceBatchRequest(string[] Sources,string Route,bool UseSavedRoutes=true,
    bool CompareOnly=false,string? Revision=null,bool Confirm=false);
public sealed record TvSourceBatchEntry(string Id,string Name,string? Route,string? Revision,
    string State,string? Issue=null);
public sealed record TvSourceBatchReview(TvSourceBatchEntry[] Sources,bool CompareOnly,string Revision);
public sealed record TvSourceBatchResult(string Id,string Name,string? Route,string State,
    BroadcastRefresh? Changes=null,string? Issue=null);
public sealed record TvSourceBatchProgress(int Completed,int Total,TvSourceBatchResult Source);
public sealed record TvSourceBatchSummary(TvSourceBatchResult[] Sources,bool CompareOnly,bool Cancelled);

public static partial class TvLibrary
{
    internal static string BatchIssue(Exception error)
    {
        string message=error.Message;
        return message.Contains("://")||message.Contains(@":\")?
            "Check source or protected route.":Title(message,220);
    }
    internal static TvSourceBatchEntry[] PrepareBatchSources(TvSourceBatchRequest request,CancellationToken token)
    {
        lock(Gate)
        {
            var config=Read();
            var sources=config.Added.Values.Concat(Defaults.Value).DistinctBy(source=>source.Id)
                .ToDictionary(source=>source.Id,StringComparer.Ordinal);
            var entries=new List<TvSourceBatchEntry>();
            foreach(string id in request.Sources)
            {
                token.ThrowIfCancellationRequested();
                if(!sources.TryGetValue(id,out var source))
                {
                    entries.Add(new(id,"Removed source",null,null,"unavailable","The source was removed."));
                    continue;
                }
                if(!config.Enabled.Contains(id)||source.Local)
                {
                    entries.Add(new(id,source.Name,null,null,"unavailable",
                        source.Local?"Re-import the local list.":"Source is off."));
                    continue;
                }
                string? saved=config.AutoUpdates.GetValueOrDefault(id)?.Route;
                string route=request.UseSavedRoutes&&!string.IsNullOrWhiteSpace(saved)?saved:request.Route;
                if(config.Retry.TryGetValue(id,out var retry)&&retry>DateTimeOffset.UtcNow)
                {
                    entries.Add(new(id,source.Name,route,null,"deferred","Waiting time until "+retry.LocalDateTime.ToString("g")));
                    continue;
                }
                try
                {
                    var reviewed=PrepareSourceRefresh(config,new(id,route,request.CompareOnly)).Review;
                    entries.Add(new(id,source.Name,reviewed.Route,reviewed.Revision,"ready"));
                }
                catch(Exception error)when(error is IOException or FormatException or InvalidOperationException or
                    UnauthorizedAccessException or System.Text.Json.JsonException or System.Security.Cryptography.CryptographicException)
                {entries.Add(new(id,source.Name,route,null,"unavailable",BatchIssue(error)));}
            }
            return entries.ToArray();
        }
    }
}

public sealed partial class Engine
{
    public TvSourceBatchReview PreviewBroadcastBatch(TvSourceBatchRequest request,CancellationToken token=default)
    {
        TvLibrary.Require();
        string[] ids=request.Sources??[];
        if(ids.Length is <1 or >4096||ids.Any(id=>string.IsNullOrWhiteSpace(id)||id.Length>192)||
            ids.Distinct(StringComparer.Ordinal).Count()!=ids.Length||
            string.IsNullOrWhiteSpace(request.Route)||request.Route=="direct")
            throw new FormatException(I18n.Diagnostic("Up to 4096 different online sources and choose a protected standard route.", "c6d19979aef0"));
        string root=Storage.Root;
        var entries=TvLibrary.PrepareBatchSources(request,token);
        lock(gate)
        {
            TvLibrary.Require(root);
            for(int i=0;i<entries.Length;i++)
            {
                token.ThrowIfCancellationRequested();
                var entry=entries[i];
                if(entry.State!="ready"||entry.Route==null||entry.Revision==null)continue;
                try{entries[i]=entry with{Revision=StampBroadcastRoute(entry.Route,entry.Revision)};}
                catch(FormatException error)
                {entries[i]=entry with{State="unavailable",Revision=null,Issue=error.Message};}
            }
            string revision=BroadcastRevision(new{Profile=root,request.Route,request.UseSavedRoutes,request.CompareOnly,Entries=entries});
            return new(entries,request.CompareOnly,revision);
        }
    }
    public async Task<TvSourceBatchSummary> RefreshReviewedBroadcastBatch(TvSourceBatchRequest request,CancellationToken token,
        IProgress<TvSourceBatchProgress>? progress=null)
    {
        string root=Storage.Root;
        var review=PreviewBroadcastBatch(request,token);
        TvLibrary.Require(root);
        if(!request.Confirm||review.Revision!=request.Revision)
            throw new FormatException(I18n.Diagnostic("Reconfirm sources, routes and update preview.", "0176e662c86f"));
        using var stop=CancellationTokenSource.CreateLinkedTokenSource(token,lifetime.Token);
        var completed=new TvSourceBatchResult[review.Sources.Length];
        // Different sources may load together; the individual source refresh
        // still enforces its own policy, route and revision.
        using var slots=new SemaphoreSlim(2,2);
        int finished=0;
        async Task RefreshOne(TvSourceBatchEntry entry,int index)
        {
            bool entered=false;TvSourceBatchResult result;
            try
            {
                if(entry.State!="ready"||entry.Route==null||entry.Revision==null)
                    result=new(entry.Id,entry.Name,entry.Route,entry.State,Issue:entry.Issue);
                else
                {
                    await slots.WaitAsync(stop.Token).ConfigureAwait(false);entered=true;
                    TvLibrary.Require(root);
                    var changes=await RefreshReviewedBroadcast(new(entry.Id,entry.Route,review.CompareOnly,entry.Revision,true),stop.Token).ConfigureAwait(false);
                    result=new(entry.Id,entry.Name,entry.Route,changes.Unchanged?"unchanged":review.CompareOnly?"compared":"updated",changes);
                }
            }
            catch(OperationCanceledException)
            {
                result=new(entry.Id,entry.Name,entry.Route,stop.IsCancellationRequested?"cancelled":"interrupted",
                    Issue:stop.IsCancellationRequested?"Update cancelled.":"Source has been changed or the time limit reached.");
            }
            catch(Exception error)when(error is not OutOfMemoryException)
            {result=new(entry.Id,entry.Name,entry.Route,"failed",Issue:TvLibrary.BatchIssue(error));}
            finally{if(entered)slots.Release();}
            completed[index]=result;
            progress?.Report(new(Interlocked.Increment(ref finished),completed.Length,result));
        }
        await Task.WhenAll(review.Sources.Select(RefreshOne)).ConfigureAwait(false);
        return new(completed,review.CompareOnly,stop.IsCancellationRequested);
    }
}
