namespace MultiTunnelDL.Core;

public sealed record DiscoverySeed(string Id,string Target)
{
    public override string ToString()=>Target;
}
public sealed record WinMxCacheResult(string Route, WinMxCacheReply Reply)
{
    public object Summary()=>new { Reply.Received,Reply.Unusable,Reply.Duplicates,Accepted=Reply.Nodes.Length };
}

public sealed partial class Engine
{
    public const string WinMxCacheRole="WinMX · Peer Cache";

    public DiscoverySeed[] DiscoverySeeds(string role)
    {
        lock(gate) return DiscoverySeeds(state.Settings,role);
    }

    public static object SavedDiscoverySummary(string role)=>DescribeDiscoverySeeds(DiscoverySeeds(Storage.Read().Settings,role));
    public object DiscoverySummary(string role)=>DescribeDiscoverySeeds(DiscoverySeeds(role));

    private static object DescribeDiscoverySeeds(DiscoverySeed[] entries) =>
        new { Count=entries.Length, Ids=entries.Select(item=>item.Id).ToArray() };

    private static DiscoverySeed[] DiscoverySeeds(Settings settings,string role)
    {
        string? raw=role switch
        {
            WinMxCacheRole=>settings.LocalWinMxCaches,
            AresDhtRole=>settings.LocalAresDhtSeeds,
            _=>throw new FormatException(I18n.Diagnostic("Unknown source type.", "848c675bd2b2"))
        };
        return NormalizeSeeds(role,(raw??"").Split('\n',StringSplitOptions.RemoveEmptyEntries),false);
    }

    internal static DiscoverySeed[] NormalizeSeeds(string role,string[] values,bool strict)
    {
        int limit=LocalSourceLibrary.Limit(role);
        if(limit==0 || strict && values.Length>limit)throw new FormatException(I18n.Diagnostic("Too many or unknown starting goals.", "81cd0fc03217"));
        var unique=new Dictionary<string,DiscoverySeed>(StringComparer.Ordinal);
        foreach(string raw in values.Take(limit))
        {
            string value=raw.ToLowerInvariant();
            if(!LocalSourceLibrary.CanApply(role,value))
            {
                if(strict)throw new FormatException(I18n.Diagnostic("Unusable starting target.", "477b9029724b"));
                continue;
            }
            unique.TryAdd(value,new(LocalSourceLibrary.Hash(role+"|"+value)[..20],value));
        }
        return unique.Values.ToArray();
    }

    public string ClearDiscoverySeeds(string role)=>SaveDiscoverySeeds(role,[]);

    public string SaveDiscoverySeeds(string role,string[] selected)
    {
        var seeds=NormalizeSeeds(role,selected,true);
        var next=string.Join("\n",seeds.Select(s=>s.Target));
        lock(gate)
        {
            var settings=state.Settings;
            var old=(settings.LocalWinMxCaches,settings.LocalAresDhtSeeds);
            switch(role)
            {
                case WinMxCacheRole: settings.LocalWinMxCaches=next;break;
                case AresDhtRole: settings.LocalAresDhtSeeds=next;break;
                default: throw new FormatException(I18n.Diagnostic("Unknown source type.", "848c675bd2b2"));
            }
            try { Storage.Save(state); }
            catch { (settings.LocalWinMxCaches,settings.LocalAresDhtSeeds)=old;throw; }
        }
        return $"{seeds.Length} Launch targets for: {role} Saved. No connection started.";
    }

    private DiscoverySeed SelectedSeed(string role,string id)=>DiscoverySeeds(role).FirstOrDefault(x=>x.Id==id)
        ?? throw new FormatException(I18n.Diagnostic("The destination is no longer in the saved list.", "0bfccad1428b"));

    private int activeDiscovery;
    private async Task<T> WithDiscoveryTarget<T>(string role,string id,
        Func<DiscoverySeed,Transport,RouteServiceChoice,CancellationToken,Task<T>> query,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var seed=SelectedSeed(role,id);
        if(offlineFixture)throw new InvalidOperationException(I18n.Diagnostic("Node retrieval is locked in offline mode.", "bbcc3927b4cc"));
        OfflineTestGuard.RequireLive();
        if(Interlocked.CompareExchange(ref activeDiscovery,1,0)!=0)
            throw new IOException(I18n.Diagnostic("A node retrieval is already running.", "3d77fbb32541"));
        try
        {
            using var budget=CancellationTokenSource.CreateLinkedTokenSource(token,lifetime.Token);
            budget.CancelAfter(TimeSpan.FromSeconds(22));
            using var rules=UseDomainFilter(DomainFilterUse.Torrent);
            return await UseProtectedLegacyTransport(async (route,choice)=>
            {
                budget.Token.ThrowIfCancellationRequested();
                _=SelectedSeed(role,id);
                var result=await query(seed,route,choice,budget.Token);
                _=SelectedSeed(role,id);
                return result;
            },budget.Token);
        }
        catch(OperationCanceledException) when(!token.IsCancellationRequested&&!lifetime.IsCancellationRequested)
        {throw new IOException(I18n.Diagnostic("time limit for the individual node query is reached.", "7659418c7484"));}
        catch(InvalidDataException e){throw new IOException(e.Message,e);}
        finally{Volatile.Write(ref activeDiscovery,0);}
    }

    public Task<WinMxCacheResult> QueryWinMxCache(string id,int port,CancellationToken token)
    {
        if(port is <7950 or >7952) throw new FormatException(I18n.Diagnostic("Select cache port 7950, 7951 or 7952.", "e45850cb9752"));
        return WithDiscoveryTarget<WinMxCacheResult>(WinMxCacheRole,id,async (seed,transport,choice,ct)=>
        {
            await using var stream=await transport.OpenTarget(seed.Target,port,ct);
            using var deadline=CancellationTokenSource.CreateLinkedTokenSource(ct);
            deadline.CancelAfter(TimeSpan.FromSeconds(7));
            return new(choice.Name,await WinMxPeerCache.Read(stream,deadline.Token));
        },token);
    }
}
