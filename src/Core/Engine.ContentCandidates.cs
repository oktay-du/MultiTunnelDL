using System.Security.Cryptography;
using System.Text.Json;

namespace MultiTunnelDL.Core;

public sealed partial class Engine
{
    private readonly Dictionary<string,ContentDiscovery> candidateCache=new();
    private readonly Dictionary<string,DateTimeOffset> candidateLimits=new();
    private SearchSourceOption[]? fakeCandidateSources;
    private Func<string,string[],CancellationToken,Task<SearchResults>>? fakeCandidateQuery;

    internal void CandidateFixture(SearchSourceOption[] providers,Func<string,string[],CancellationToken,Task<SearchResults>> search)
    {
        if(!offlineFixture || !OfflineTestGuard.Active)throw new InvalidOperationException(I18n.Diagnostic("Offline test only.", "3c8794fc0a7d"));
        lock(gate){fakeCandidateSources=[..providers];fakeCandidateQuery=search;}
    }

    private SearchSourceOption[] AllowedProviders(DownloadItem job)=>(fakeCandidateSources??ContentProviders())
        .Where(s=>s.QueryMode=="text" && AllowsNetworkAction(ContentNetwork(s.Network),"search") &&
            AllowsNetworkAction(ContentNetwork(s.Network),"sources") && AllowsNetworkAction(ContentNetwork(s.Network),"identity")
            && !PrivateTarget(job,ContentNetwork(s.Network))).ToArray();

    // Separate approval key for unfinished files. Never use it as a proof of byte identity.
    private static string CandidateKey(DownloadItem job,string query,string identity,SearchSourceOption[] providers)=>
        Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new {
            job.Id,job.Kind,job.Url,job.Total,job.SharingRevision,query,identity,providers
        })));

    private string PendingName(DownloadItem item)
    {
        if(Protection(item)!="local" || item.SharingStopped || item.Builtin!=null ||
            item.Kind is not ("http" or "ftp" or "ftps" or "ed2k" or "gnutella" or "ares" or "fasttrack" or "torrent" or "usenet"))
            return "";
        if(item.Kind is "http" or "ftp" or "ftps" && (!Uri.TryCreate(item.Url,UriKind.Absolute,out var link)
            || link.AbsolutePath.Trim('/').Length==0 || link.Query.Length>0 || link.Fragment.Length>0))return "";
        string name=TaskName(item).Trim();
        if(name.Length is <2 or >200 || name.Any(char.IsControl) || name.IndexOfAny(['/', '\\', '?', '#', '=', '@', ':'])>=0 ||
            string.Equals(name,item.Host,StringComparison.OrdinalIgnoreCase))return "";
        return name;
    }

    private ContentView PendingSnapshot(DownloadItem item,ContentDiscovery? discovery=null)
    {
        string origin=ContentNetwork(item.Kind,item.Url),query=PendingName(item);
        var providers=query==""?[]:AllowedProviders(item);
        string? revision=providers.Length==0?null:CandidateKey(item,query,"pending",providers);
        var networks=ContentNetworks.ToList();
        if(networks.All(n=>n.Id!=origin))networks.Insert(0,(origin,origin.ToUpperInvariant()));
        var slots=networks.OrderByDescending(n=>n.Id==origin).Select(n=>{
            string search=discovery?.Status.GetValueOrDefault(n.Id)??"unchecked";
            var hits=discovery?.Hits.Where(f=>f.Network==n.Id).Select(h=>h with {
                Evidence=h.Evidence=="different"?"different":"candidate",Reference=null,ReviewId=null,
                NetworkId=AllowsNetworkAction(n.Id,"identity")?h.NetworkId:null
            }).ToArray()??[];
            return new ContentSlot(n.Id,n.Title,n.Id==origin,"pending",n.Id==origin?item.Status:
                hits.Length>0?$"{hits.Length} Unchecked hits":"Waiting for a full file",search,hits,null);
        }).ToArray();
        return new(item.Id,TaskName(item),TaskCategory(item),[..item.ContentTags??[]],"pending",
            new("",item.Total??0,false,[]),discovery?.At??DateTimeOffset.UtcNow,query,slots,
            [revision==null?"No permitted name search available.":"Hits are provisional, byte checking and release only after completion."])
            {SearchRevision=revision};
    }

    private async Task<ContentView> FindPending(ContentRequest request,CancellationToken cancellation)
    {
        using var stop=CancellationTokenSource.CreateLinkedTokenSource(cancellation,lifetime.Token);
        var token=stop.Token;
        await contentWork.WaitAsync(token).ConfigureAwait(false);
        try
        {
            (DownloadItem Item,ContentView View) Validate()
            {
                var item=state.Jobs.Find(j=>j.Id==request.Id && !IsLibraryDownload(j)) ??
                    throw new IOException(I18n.Diagnostic("Download completed or removed. Check again.", "f314b01cd222"));
                var view=PendingSnapshot(item);
                if(request.ExpectedKey==null || view.SearchRevision!=request.ExpectedKey)
                    throw new IOException(I18n.Diagnostic("Changed or private search. Check names and sources again.", "e2bf9a393c25"));
                return (item with {},view);
            }
            DownloadItem copy; ContentView preview;
            lock(gate)(copy,preview)=Validate();
            var found=await RequestCandidates(copy,preview.Identity,preview.Query,preview.SearchRevision,token).ConfigureAwait(false);
            lock(gate)return PendingSnapshot(Validate().Item,found);
        }
        finally{contentWork.Release();}
    }

    // contentWork serializes duplicate requests. SearchSelectedSources fans out across unrelated providers.
    private async Task<ContentDiscovery> RequestCandidates(DownloadItem job,ContentIdentity identity,string query,
        string? pendingRevision,CancellationToken token)
    {
        SearchSourceOption[] providers,active;
        string key;
        string identityKey=pendingRevision==null?identity.Key:"pending";
        lock(gate)
        {
            providers=AllowedProviders(job);
            if(providers.Length==0)throw new IOException(I18n.Diagnostic("No suitable search source is activated.", "3e5442138513"));
            key=CandidateKey(job,query,identityKey,providers);
            if(pendingRevision!=null && pendingRevision!=key)throw new IOException(I18n.Diagnostic("Search sources changed.", "1a589952cfc9"));
            var now=DateTimeOffset.UtcNow;
            foreach(var id in candidateLimits.Where(x=>x.Value<=now).Select(x=>x.Key).ToArray())candidateLimits.Remove(id);
            if(candidateCache.TryGetValue(key,out var cache) && cache.At<=now &&
                now-cache.At<(cache.Status.Values.All(s=>s=="complete")?TimeSpan.FromMinutes(2):TimeSpan.FromSeconds(15)))
                return cache;
            active=providers.Where(p=>!candidateLimits.ContainsKey(p.Id)).ToArray();
        }
        string[] ids=active.Select(s=>s.Id).ToArray();
        SearchResults results;
        if(ids.Length==0)results=new([],[]);
        else if(fakeCandidateQuery!=null && offlineFixture && OfflineTestGuard.Active)
            results=await fakeCandidateQuery(query,ids,token).ConfigureAwait(false);
        else if(offlineFixture || OfflineTestGuard.Active)throw new IOException(I18n.Diagnostic("No simulated source available.", "5ebba9f4cbe4"));
        else results=await SearchSelectedSources(query,ids,token,limit:400).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        var assessment=AssessContentSearch(identity,query,providers,results);
        lock(gate)
        {
            foreach(var source in results.Sources??[])
                if(source.IndexerFailure?.RetryAt is {} until && until>DateTimeOffset.UtcNow &&
                    ids.Contains(source.Id) && candidateLimits.GetValueOrDefault(source.Id)<until)candidateLimits[source.Id]=until;
            var current=state.Jobs.Find(j=>j.Id==job.Id);
            if(current==null || Protection(current)!="local" || current.SharingStopped ||
                key!=CandidateKey(current,query,identityKey,AllowedProviders(current)))
                throw new IOException(I18n.Diagnostic("Changed order or permissions during search.", "e3b1b76e0acb"));
            if(candidateCache.Count>=12)candidateCache.Remove(candidateCache.MinBy(p=>p.Value.At).Key);
            candidateCache[key]=assessment;
        }
        return assessment;
    }
}

