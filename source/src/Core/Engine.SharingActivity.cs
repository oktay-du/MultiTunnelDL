using System.Security.Cryptography;
using System.Text;

namespace MultiTunnelDL.Core;

public sealed record SharingActivity(string Id,string Target,string Policy,string Phase,string Detail,
    DateTimeOffset? Updated,long SentBytes,bool ExternalSourceObserved,bool ReceiptConfirmed);
internal sealed record ShareAttempt(string Id,string Target,string Phase,string Reason,DateTimeOffset At);

public sealed partial class Engine
{
    // Identical payloads share a target identity within one local profile. Never include URLs, object paths or accounts.
    private static string SharingId(string key,string target)=>ContentFiles.Hex(SHA256.HashData(
        Encoding.UTF8.GetBytes($"MultiTunnelDL/target/1\n{LocalUsers.SelectedId??"default"}\n{key}\n{target}")));

    private void RecordShareAttempt(string jobId,string key,IEnumerable<string> targets,string phase,string reason)
    {
        lock(gate)
        {
            var job=state.Jobs.Find(j=>j.Id==jobId);
            if(job?.ContentProof?.Identity.Key!=key || job.SharingStopped && phase!="stopped")return;
            var old=job.SharingAttempts;
            var selected=targets.Distinct().ToArray();
            var now=DateTimeOffset.UtcNow;
            job.SharingAttempts=[..old.Where(a=>!selected.Contains(a.Target)),
                ..selected.Select(t=>new ShareAttempt(SharingId(key,t),t,phase,reason,now))];
            bool announced=phase=="announced" && selected.Any(t=>!old.Any(a=>a.Target==t && a.Phase=="announced"));
            try {SaveWithNotice(job,announced?"shared":null);}
            catch{job.SharingAttempts=old;throw;}
        }
    }

    public SharingActivity[] SharingStatus(string jobId)
    {
        lock(gate)
        {
            var job=ContentJob(jobId);
            if(job.ContentProof is not {} proof || proof.Path!=job.File)
                throw new IOException(I18n.Diagnostic("Check the job locally first.", "a9543a77bc58"));
            return ContentNetworks.Select(network=>Activity(job,proof.Identity,network.Id)).ToArray();
        }
    }

    private SharingActivity Activity(DownloadItem job,ContentIdentity identity,string target,bool verifiedLocal=false)
    {
        string id=SharingId(identity.Key,target);
        string policy=RuleFor(job,target)?.Mode??"ask";
        var prior=job.SharingAttempts.FirstOrDefault(a=>a.Id==id);
        var phase=prior?.Phase??"idle";
        string text=prior?.Reason??"No disclosure requested";
        DateTimeOffset? at=prior?.At;
        bool observed=false;
        long sent=0;
        SharingActivity Result()=>new(id,target,policy,phase,text,at,sent,observed,false);
        if(job.SharingStopped)
        {
            phase="stopped";text="Stopped for this job";
            return Result();
        }
        if(!verifiedLocal && Protection(job)!="local")
        {
            phase="blocked";text="Protected or unexplained origin";
            return Result();
        }
        if(target=="torrent" || target=="torrent-i2p")
        {
            var active=localTorrentSeeds.Values.Where(s=>s.Kind==target &&
                string.Equals(s.File,job.File,StringComparison.OrdinalIgnoreCase)).ToList();
            if(job.Kind==target)active.Add(job);
            foreach(var item in active)
            {
                if(torrentSeeds.TryGetValue(item.Id,out var seed))
                {
                    phase=seed.Cancellation.IsCancellationRequested?"paused":seed.BytesVerified?"active":"prepared";
                    text=phase=="paused"?"Seeding is ended":seed.BytesVerified?"Seeding Active":"Unit test runs";
                    sent+=Math.Max(0,Interlocked.Read(ref seed.Uploaded));
                }
                else if(waitingTorrentSeeds.Contains(item.Id)){phase="waiting";text="Wait for the protected route";}
                else if(torrentSeedResults.TryGetValue(item.Id,out var last))
                {
                    sent+=Math.Max(0,last.Uploaded);
                    if(phase=="idle"){phase="stopped";text="Seeds are ending";}
                }
            }
        }
        if(AutomaticTargets.Contains(target))
        {
            var members=identity.Files.DistinctBy(f=>(f.Length,f.Sha256)).ToArray();
            var count=members.Count(f=>ContentListed(target,f));
            if(count>0)
            {
                var approvals=ContentGrants(job.Id).Where(c=>c.Target==target && c.Phase is "listed" or "offered").ToArray();
                var since=approvals.Length==0 ? job.CompletedAt??DateTimeOffset.MaxValue:approvals.Min(c=>c.Created);
                if(approvals.Length!=0)at=approvals.Max(c=>c.Created);
                phase="waiting";text=$"{count}/{members.Length} Entered · Waiting for service and route";
                void Upload(long bytes,DateTimeOffset time)
                {
                    if(time<since || bytes<=0)return;
                    sent=sent>long.MaxValue-bytes?long.MaxValue:sent+bytes;
                    if(!at.HasValue || time>at)at=time;
                }
                if(target=="ed2k")
                {
                    bool Match(string digest)=>members.Any(f=>string.Equals(f.Ed2k,digest,StringComparison.OrdinalIgnoreCase)
                        || f.LegacyEd2k!=null && string.Equals(f.LegacyEd2k,digest,StringComparison.OrdinalIgnoreCase));
                    var records=state.Ed2kPublications.SelectMany(r=>r.Files).Concat(ed2kShareStatus.Publications)
                        .Where(r=>r.CheckedAt>=since && Match(r.Digest)).OrderByDescending(r=>r.CheckedAt).ToArray();
                    observed=members.All(f=>records.Any(p=>p.Phase=="source-observed" &&
                        string.Equals(p.Digest,f.Ed2k,StringComparison.OrdinalIgnoreCase)));
                    if(observed){phase="observed";text="Found as Kad source";}
                    else if(records.Any(r=>r.Phase=="offer-sent")){phase="announced";text="Offer sent to servers";}
                    if(records.Length>0)at=records[0].CheckedAt;
                    foreach(var upload in state.Ed2kUploads.Where(p=>p.StartedAt>=since && Match(p.Digest)))
                        Upload(upload.BytesSent,upload.FinishedAt);
                }
                else if(target=="gnutella")
                {
                    var ids=members.Select(GnutellaId).ToHashSet(StringComparer.Ordinal);
                    if(gnutellaSharingStatus.Phase=="serving" && gnutellaSharing!=null &&
                        ids.All(i=>gnutellaSharing.Offered.Any(s=>s.File.Sha1==i)))
                    {phase="prepared";text="Gnutella service active · no receipt";}
                    foreach(var upload in state.GnutellaUploads.Where(p=>p.Kind!="thex" && ids.Contains(p.Sha1)))
                        Upload(upload.BytesSent,upload.FinishedAt);
                }
                else
                {
                    phase="announced";text="Offered on your own OpenNap server";
                    foreach(var upload in state.OpenNapUploads.Where(p=>p.StartedAt>=since &&
                        members.Any(f=>f.Length==p.Size && f.Md5.Equals(p.Md5,StringComparison.OrdinalIgnoreCase))))
                        Upload(upload.BytesSent,upload.FinishedAt);
                }
            }
            else if(approvedShares.Values.Any(g=>g.Job.Id==job.Id && g.Key==identity.Key && g.Origin.Target==target && g.Until>DateTimeOffset.UtcNow))
            {phase="prepared";text="Once released";}
            else if(phase is "listed" or "announced"){phase="stopped";text="Not registered";}
        }
        if(sent>0){phase="transferred";text=$"{sent:N0} Bytes sent · Receipt not confirmed";}
        if(policy=="private" || !NetworkPermits(state.Settings,target,"offer"))
        {
            if(phase is "idle" or "failed" or "prepared" or "blocked")
            {phase="blocked";text="New offers blocked";}
            else text+=" · New offers blocked";
        }
        return Result();
    }
}
