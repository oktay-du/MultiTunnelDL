using System.Security.Cryptography;
using System.Text.Json;

namespace MultiTunnelDL.Core;

public sealed record SharingRule(string Source,string Category,string Target,string Mode,bool RightsConfirmed,DateTimeOffset Since);
public sealed record SharingRuleSet(string Revision,SharingRule[] Rules,string[] AutomaticTargets,string Default="ask");
public sealed record SharingEdit(string Revision,string Source,string Category,string Target,string Mode,bool RightsConfirmed=false);

public sealed partial class Engine
{
    private static readonly string[] AutomaticTargets=["ed2k","gnutella","opennap"];
    private static bool MatchesRule(SharingRule r,string source,string category,string target)=>
        r.Source==source && r.Target==target && r.Category.Equals(category,StringComparison.OrdinalIgnoreCase);

    public SharingRuleSet SharingRules()
    {
        lock(gate)
        {
            var rules=state.ContentSharingRules.OrderBy(r=>r.Source,StringComparer.Ordinal).ThenBy(r=>r.Category,StringComparer.Ordinal)
                .ThenBy(r=>r.Target,StringComparer.Ordinal).ToArray();
            return new(ContentFiles.Hex(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(rules))),rules,[..AutomaticTargets]);
        }
    }

    public SharingRuleSet ChangeSharingRule(SharingEdit change)
    {
        if(change==null || string.IsNullOrWhiteSpace(change.Category) || change.Category.Trim() is "*" or "?" ||
            change.Mode is not ("private" or "ask" or "automatic") ||
            !ContentNetworks.Any(n=>n.Id==change.Source) || !ContentNetworks.Any(n=>n.Id==change.Target))
            throw new FormatException(I18n.Diagnostic("Select Source, Unique Category, Target and Mode.", "8be81e34f177"));
        var category=ContentCategories.NormalizeCategory(change.Category);
        if(change.Mode=="automatic" && (!change.RightsConfirmed || !AutomaticTargets.Contains(change.Target) ||
            change.Source is "torrent-i2p" || category==ContentCategories.Unknown || change.Source==change.Target))
            throw new FormatException(I18n.Diagnostic("Automatic requires another supported network, a specific category and confirmed sharing rights.", "d6f554bbb635"));
        if(change.Mode!="automatic" && change.RightsConfirmed)
            throw new FormatException(I18n.Diagnostic("A permanent confirmation is only allowed in the case of an automatic rule.", "0e040020475e"));
        lock(gate)
        {
            var before=SharingRules();
            if(change.Revision!=before.Revision)throw new IOException(I18n.Diagnostic("Release rules changed. Reload.", "92069d3d9c73"));
            var old=state.ContentSharingRules;
            var next=old.Where(r=>!MatchesRule(r,change.Source,category,change.Target)).ToList();
            if(change.Mode!="ask")
                next.Add(new(change.Source,category,change.Target,change.Mode,change.RightsConfirmed,DateTimeOffset.UtcNow));
            if(next.Count>256)throw new IOException(I18n.Diagnostic("A maximum of 256 release rules per profile.", "d08b493f88bc"));
            var invalid=approvedShares.Values.Where(g=>change.Mode=="private" && g.Origin.Target==change.Target &&
                ShareSource(g.Job)==change.Source && category.Equals(TaskCategory(g.Job),StringComparison.OrdinalIgnoreCase)).Select(g=>g.Origin.Id).ToHashSet();
            var saved=state.SharePermits;
            state.ContentSharingRules=next;
            state.SharePermits=[..saved.Where(g=>!invalid.Contains(g.Origin.Id))];
            try{Storage.Save(state);}
            catch{state.ContentSharingRules=old;state.SharePermits=saved;throw;}
            foreach(string key in invalid)approvedShares.Remove(key);
            return SharingRules();
        }
    }

    private static string ShareSource(DownloadItem job)=>PermissionNetwork(ContentNetwork(job.Kind,job.Url));
    private SharingRule? RuleFor(DownloadItem job,string network)
    {
        var source=ShareSource(job);
        var category=TaskCategory(job);
        return state.ContentSharingRules.FirstOrDefault(r=>MatchesRule(r,source,category,network));
    }

    private bool PrivateTarget(DownloadItem job,string target)
    {
        lock(gate)return job.SharingStopped || RuleFor(job,target)?.Mode=="private";
    }

    private static bool Confidential(DownloadItem job,bool originalSwarm=false)
    {
        // An explicitly configured I2P seed stays within I2P. All cross-network operations remain restricted.
        if((IsI2p(job.Host) && !(originalSwarm && job.Kind==I2pTorrentKind)) || job.Host.TrimEnd('.').EndsWith(".onion",StringComparison.OrdinalIgnoreCase) ||
            (job.ContentTags??[]).Any(t=>t?.Trim().ToLowerInvariant() is "privat" or "private" or "vertraulich" or "confidential" or "no-share"))
            return true;
        if(Uri.TryCreate(job.Url,UriKind.Absolute,out var url) && url.Scheme is "http" or "https" or "ftp" or "ftps")
        {
            if(url.UserInfo.Length>0)return true;
            var keys=url.Query.TrimStart('?').Split('&').Select(pair=>Uri.UnescapeDataString(pair.Split('=')[0]).ToLowerInvariant());
            if(keys.Any(name=>name is "key" or "api_key" or "apikey" or "token" or "access_token" or "auth" or "sig" or "signature" or
               "passkey" or "password" or "secret" or "session" || name.StartsWith("x-amz-") || name.StartsWith("x-goog-")))return true;
        }
        return false;
    }

    // A file picked directly in a legacy share dialog still belongs to its saved download.
    private void ReviewSharePaths(ReleaseBatch batch,string target)
    {
        var files=batch.Parts.Select(p=>p.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach(var job in state.Jobs.Where(IsLibraryDownload))
        {
            if(!files.Contains(job.File) && !(job.ContentProof?.Identity.Package==true &&
                job.ContentProof.Path==job.File && files.Any(p=>ContentRelocation.Covers(job.File,p))))continue;
            RequireShareTarget(job,target);
        }
    }

    private void RequireShareTarget(DownloadItem job,string target,SharingRule? automatic=null)
    {
        RequireNetworkAction(target,"offer");
        if(PrivateTarget(job,target) || Protection(job)!="local")
            throw new IOException(I18n.Diagnostic("Release blocked by origin, order stop or private destination rule.", "90ff0d96268f"));
        if(automatic!=null && (RuleFor(job,target)!=automatic || !AutomaticEligible(job,automatic)))
            throw new IOException(I18n.Diagnostic("The release rule or order has been changed.", "9d40b7c5e0e4"));
    }

    private static bool AutomaticEligible(DownloadItem job,SharingRule rule)
    {
        if(!CanBundle(job) || job.SharingStopped || rule.Mode!="automatic" || !rule.RightsConfirmed ||
            !AutomaticTargets.Contains(rule.Target) || job.CompletedAt is not {} completed ||
            completed<rule.Since || completed>DateTimeOffset.UtcNow || rule.Source==rule.Target ||
            !MatchesRule(rule,ShareSource(job),TaskCategory(job),rule.Target) || rule.Category==ContentCategories.Unknown ||
            job.ContentProof is not {} proof || proof.Path!=job.File || job.Checksum?.Matches==false ||
            job.Archive is {Status:not "finished"} || job.Kind=="torrent-i2p")return false;
        if(Uri.TryCreate(job.Url,UriKind.Absolute,out var uri) && uri.Scheme is "http" or "https" or "ftp" or "ftps"
            && (uri.Query.Length>0 || uri.Fragment.Length>0))return false;
        return true;
    }

    private async Task<ContentShareResult[]> ApplyCompletedRules(string id,CancellationToken token,long? revision=null)
    {
        SharingRule[] rules;
        DownloadItem job;
        lock(gate)
        {
            if(state.ContentSharingRules.Count==0)return [];
            job=ContentJob(id);
            if(revision.HasValue && revision!=job.SharingRevision)return [];
            rules=state.ContentSharingRules.Where(rule=>AutomaticEligible(job,rule) &&
                NetworkPermits(state.Settings,rule.Target,"offer")).ToArray();
        }
        if(rules.Length==0)return [];
        return await PrepareContentSharesCore(id,job.ContentProof!.Identity.Key,rules.Select(r=>r.Target).Distinct().ToArray(),
            null,token,automatic:rules,expectedRevision:job.SharingRevision).ConfigureAwait(false);
    }

    internal Task<ContentShareResult[]> ApplyCompletedRulesFixture(string id,CancellationToken token)
    {
        if(!offlineFixture || !OfflineTestGuard.Active)throw new InvalidOperationException(I18n.Diagnostic("Offline test only.", "3c8794fc0a7d"));
        return ApplyCompletedRules(id,token);
    }
}
