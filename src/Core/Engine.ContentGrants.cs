namespace MultiTunnelDL.Core;

public sealed record ShareOrigin(string Id,string JobId,string Target,DateTimeOffset Created);
internal sealed record SavedSharePermit(ShareOrigin Origin,string Key,string[] Members,string Stamp,string? Accepted=null);
public sealed record ContentGrant(string Id,string JobId,string Target,int Files,string Phase,
    DateTimeOffset Created,DateTimeOffset? Expires=null,bool Handoff=false);
public sealed record ContentGrantRequest(string Id);

public sealed partial class Engine
{
    // Desktop consent only. A short-lived handoff to a different process needs a second, explicit opt-in.
    private sealed record PendingShare(ShareOrigin Origin,DownloadItem Job,string Key,string[] Members,
        DateTimeOffset Until,string? Server,bool Handoff,string? Accepted=null)
    {
        internal bool Running;
    }
    private readonly Dictionary<string,PendingShare> approvedShares=new(StringComparer.Ordinal);

    private static ShareOrigin NewShareOrigin(string jobId,string target)=>
        new(Guid.NewGuid().ToString("N"),jobId,target,DateTimeOffset.UtcNow);

    private static string ShareStamp(DownloadItem job,string key)
    {
        var input=System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(new { job.Id, job.File,job.CompletedAt,job.Kind,job.Url,
            job.TorrentData,job.AccountName,job.SearchSource,job.BrowserOrigin,Key=key });
        return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(input));
    }

    private void RestoreContentGrants()
    {
        var now=DateTimeOffset.UtcNow;
        foreach(var entry in state.SharePermits.Take(64))
        {
            var receipt=entry.Origin;
            if(receipt.Target is not ("ed2k" or "gnutella") || receipt.Created>now ||
                now-receipt.Created>=TimeSpan.FromMinutes(15) || entry.Members.Length is 0 or >200 ||
                !Guid.TryParseExact(receipt.Id,"N",out _))continue;
            var job=state.Jobs.Find(j=>j.Id==receipt.JobId && IsLibraryDownload(j));
            if(job?.SharingStopped==true || job?.ContentProof is not {} proof || proof.Identity.Key!=entry.Key || proof.Path!=job.File ||
                Protection(job)!="local" || ShareStamp(job,entry.Key)!=entry.Stamp)continue;
            approvedShares.TryAdd(receipt.Id,new(receipt,job with {},entry.Key,entry.Members,
                receipt.Created.AddMinutes(15),null,true,entry.Accepted));
        }
        state.SharePermits.RemoveAll(r=>!approvedShares.ContainsKey(r.Origin.Id));
    }

    private void FlushSharePermits(string? consume=null)
    {
        var old=state.SharePermits;
        state.SharePermits=approvedShares.Values.Where(p=>p.Handoff&&!p.Running && p.Origin.Id!=consume)
            .Select(p=>new SavedSharePermit(p.Origin,p.Key,p.Members,ShareStamp(p.Job,p.Key),p.Accepted)).ToList();
        try{Storage.Save(state);}
        catch{state.SharePermits=old;throw;}
    }

    private bool GrantJobValid(PendingShare grant)
    {
        var job=state.Jobs.Find(j=>j.Id==grant.Job.Id && IsLibraryDownload(j));
        return job?.SharingStopped==false && job.SharingRevision==grant.Job.SharingRevision && job.ContentProof is {} proof && proof.Path==job.File && proof.Identity.Key==grant.Key &&
            Protection(job)=="local" && ShareStamp(job,grant.Key)==ShareStamp(grant.Job,grant.Key);
    }

    private void ExpireContentGrants()
    {
        var now=DateTimeOffset.UtcNow;
        foreach(var id in approvedShares.Where(x=>x.Value.Until<=now).Select(x=>x.Key).ToArray())
            approvedShares.Remove(id);
    }

    private static ContentGrant GrantInfo(PendingShare item)=>new(item.Origin.Id,item.Job.Id,
        item.Origin.Target,item.Members.Length,item.Running?"checking":"approved",item.Origin.Created,item.Until,item.Handoff);

    public ContentGrant[] ContentGrants(string? jobId=null)
    {
        lock(gate)
        {
            ExpireContentGrants();
            var origins=state.Ed2kShares.Select(s=>s.Approval).Concat(state.GnutellaShares.Select(s=>s.Approval))
                .OfType<ShareOrigin>().Concat(openNapServer?.ApprovedEntries()??[]);
            return origins.GroupBy(o=>o).Select(group=>new ContentGrant(group.Key.Id,group.Key.JobId,
                    group.Key.Target,group.Count(),group.Key.Target=="opennap"?"offered":"listed",group.Key.Created))
                .Concat(approvedShares.Values.Select(GrantInfo)).Where(x=>jobId==null||x.JobId==jobId)
                .OrderByDescending(x=>x.Created).ToArray();
        }
    }

    public ContentGrant ApproveContentTarget(string jobId,string expectedKey,string target,bool handoff=false,string? accepted=null)
    {
        if(target is not ("ed2k" or "gnutella" or "opennap"))
            throw new FormatException(I18n.Diagnostic("Choose a single supported target.", "91d8a702597c"));
        lock(gate)
        {
            ExpireContentGrants();
            var job=ContentJob(jobId);
            if(job.ContentProof is not {} proof || proof.Identity.Key!=expectedKey || proof.Path!=job.File ||
                Protection(job)!="local" || proof.Identity.Files.Length is 0 or >200)
                throw new IOException(I18n.Diagnostic("First, re-examine the complete, unprotected order.", "17fe5c7bf2ad"));
            RequireShareTarget(job,target);
            EnforceRelease(FromManifest(job,proof.Identity),accepted,preview:true);
            if(target=="opennap" && openNapServer==null)throw new IOException(I18n.Diagnostic("There is no OpenNap server.", "60ea28a54064"));
            if(handoff && target=="opennap")throw new FormatException(I18n.Diagnostic("OpenNap remains bound to the running server.", "bbcc79b8d2a3"));
            if(approvedShares.Count>=64 || approvedShares.Values.Any(a=>a.Job.Id==jobId && a.Origin.Target==target))
                throw new IOException(I18n.Diagnostic("Existing one-time releases first execute or revoke.", "6d9fe1de19fb"));
            var members=proof.Identity.Files.DistinctBy(f=>(f.Length,f.Sha256)).Where(f=>!ContentListed(target,f))
                .Select(f=>f.Sha256).ToArray();
            if(members.Length==0)throw new IOException(I18n.Diagnostic("All files are already entered for this goal.", "9e556080a36d"));
            var receipt=NewShareOrigin(jobId,target);
            var grant=new PendingShare(receipt,job,expectedKey,members,receipt.Created.AddMinutes(15),
                target=="opennap"?openNapServer?.InstanceId:null,handoff,accepted);
            approvedShares.Add(receipt.Id,grant);
            try { if(handoff)FlushSharePermits(); }
            catch{approvedShares.Remove(receipt.Id);throw;}
            return GrantInfo(grant);
        }
    }

    // Check again inside the final commit lock, after hashing and before any entry becomes visible.
    private void CheckGrant(PendingShare grant)
    {
        if(grant.Until<=DateTimeOffset.UtcNow ||
            !approvedShares.TryGetValue(grant.Origin.Id,out var current) || !ReferenceEquals(current,grant) ||
            grant.Server!=null && grant.Server!=openNapServer?.InstanceId ||
            grant.Job.ContentProof!.Identity.Files.Any(f=>!ContentListed(grant.Origin.Target,f) && !grant.Members.Contains(f.Sha256)) ||
            !GrantJobValid(grant))
            throw new IOException(I18n.Diagnostic("Release invalid, revoked or expired.", "698c44d562f6"));
    }

    public async Task<ContentShareResult> RunContentGrant(string id,CancellationToken token)
    {
        PendingShare grant;
        if(!Guid.TryParseExact(id,"N",out _))throw new FormatException(I18n.Diagnostic("Sharing ID is missing or invalid.", "123e61aa5f95"));
        lock(gate)
        {
            ExpireContentGrants();
            if(!approvedShares.TryGetValue(id,out grant!)||grant.Running)
                throw new FormatException(I18n.Diagnostic("No unused one-time release with this ID.", "97706d2b2206"));
            if(grant.Handoff)FlushSharePermits(id);
            grant.Running=true;
        }
        try
        {
            lock(gate)CheckGrant(grant);
            var results=await PrepareContentSharesCore(grant.Job.Id,grant.Key,[grant.Origin.Target],grant,token)
                .ConfigureAwait(false);
            return results[0] with { Detail=results[0].Status switch
            {
                "existing"=>"Already registered.",
                "listed"=>"Introduced to the release list.",
                "sharing"=>"Offered on its own OpenNap server.",
                _=>"Unable to release. Check the job on the desktop."
            }};
        }
        catch(Exception e)when(ContentError(e)){throw new IOException(I18n.Diagnostic("Share invalid or file modified. Check again on the desktop.", "53706a17d32c"));}
        finally{lock(gate)approvedShares.Remove(id);}
    }

    public int RevokeContentGrant(string id)
    {
        if(string.IsNullOrEmpty(id))throw new FormatException(I18n.Diagnostic("Release ID is missing.", "2f7d0824d3d3"));
        lock(gate)
        {
            if(state.SharePermits.Any(p=>p.Origin.Id==id))FlushSharePermits(id);
            var pending=approvedShares.Remove(id);
            var before=state.Ed2kShares.Count;
            var ed=state.Ed2kShares.Where(x=>x.Approval?.Id!=id).ToList();
            var count=before-ed.Count;
            if(count!=0)
            {
                SaveEd2kShares(ed);
                if(ed.Count==0)ed2kShareRun?.Stop.Cancel();
            }
            var g=state.GnutellaShares.Where(x=>x.Approval?.Id!=id).ToList();
            if(g.Count!=state.GnutellaShares.Count)
            {
                count+=state.GnutellaShares.Count-g.Count;
                SaveGnutellaShares(g);
            }
            count+=openNapServer?.RevokeApprovedEntries(id)??0;
            return count!=0?count:pending?1:0;
        }
    }

    private async Task<int> CommitContentTarget(DownloadItem job,ContentIdentity identity,string target,
        string[] paths,PendingShare? grant,CancellationToken token,ReleaseBatch batch,string? accepted,SharingRule? policy)
    {
        var origin=grant?.Origin??NewShareOrigin(job.Id,target);
        var ed=new List<Ed2kShare>();
        var g=new List<GnutellaShare>();
        OpenNapServer? server;
        lock(gate) server=openNapServer;
        Action? offer=null;
        if(target=="opennap")
        {
            if(server==null)throw new IOException(I18n.Diagnostic("Your own OpenNap server is not running.", "29f1789f32f6"));
            offer=await server.PrepareApprovedEntries(paths,origin,token).ConfigureAwait(false);
        }
        else foreach(var path in paths)
        {
            token.ThrowIfCancellationRequested();
            if(target=="ed2k")ed.Add((await Ed2kShareFiles.Prepare(path,token).ConfigureAwait(false)) with {Approval=origin});
            else g.Add((await GnutellaShareFiles.Prepare(path,token).ConfigureAwait(false)) with {Approval=origin});
        }
        lock(gate)
        {
            token.ThrowIfCancellationRequested();
            if(grant!=null)CheckGrant(grant);
            RequireShareTarget(CurrentContentJob(job),target,policy);
            EnforceRelease(batch,accepted);
            if(Protection(CurrentContentJob(job))!="local")throw new IOException(I18n.Diagnostic("Changed origin.", "28c158e43989"));
            var required=identity.Files.DistinctBy(f=>(f.Length,f.Sha256)).Where(f=>!ContentListed(target,f))
                .Select(f=>Path.GetFullPath(identity.Package?Path.Combine(job.File,f.Name):job.File)).ToArray();
            if(!required.SequenceEqual(paths,StringComparer.OrdinalIgnoreCase))
                throw new IOException(I18n.Diagnostic("Release list has been changed in the meantime.", "3f743b85e11c"));
            if(target=="ed2k")
            {
                if(state.Ed2kShares.Count+ed.Count>Ed2kShareFiles.Maximum ||
                    state.Ed2kShares.Any(x=>paths.Contains(x.Path,StringComparer.OrdinalIgnoreCase)))
                    throw new IOException(I18n.Diagnostic("eD2k share list full or conflict with another share.", "ebe4f9f01ee6"));
                SaveEd2kShares([..state.Ed2kShares,..ed]);
            }
            else if(target=="gnutella")
            {
                if(state.GnutellaShares.Count+g.Count>GnutellaShareFiles.Maximum ||
                    state.GnutellaShares.Any(x=>paths.Contains(x.Path,StringComparer.OrdinalIgnoreCase)))
                    throw new IOException(I18n.Diagnostic("Gnutella release list full or conflict with another release.", "6265481dcfc4"));
                SaveGnutellaShares([..state.GnutellaShares,..g]);
            }
            else
            {
                if(!ReferenceEquals(server,openNapServer)||offer==null)throw new IOException(I18n.Diagnostic("OpenNap servers changed.", "ef42a1a07c5c"));
                offer();
            }
            if(grant!=null)approvedShares.Remove(origin.Id);
            return paths.Length;
        }
    }
}
