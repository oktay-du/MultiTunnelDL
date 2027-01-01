namespace MultiTunnelDL.Core;

public sealed record SharingStopRequest(string Id,bool Unlock=false,long? Revision=null);
public sealed record SharingStopResult(bool Stopped,long Revision,int Permissions,int Entries,int Seeds,int Deliveries,
    string Note);

public sealed partial class Engine
{
    public bool SharingIsStopped(string id,out long revision)
    {
        lock(gate)
        {
            var job=state.Jobs.Find(j=>j.Id==id);
            revision=job?.SharingRevision??0;
            return job?.SharingStopped==true;
        }
    }

    private static bool InShareScope(DownloadItem job,string path)=>
        string.Equals(path,job.File,StringComparison.OrdinalIgnoreCase) ||
        job.ContentProof is {Identity.Package:true} proof && proof.Path==job.File &&
        ContentRelocation.Covers(job.File,path);

    private void RequireSharingPath(string path)
    {
        lock(gate)
            if(state.Jobs.Any(j=>j.SharingStopped && InShareScope(j,path)))
                throw new IOException(I18n.Diagnostic("The release for this download was stopped.", "02d020c3b7fa"));
    }

    // Revocation is local, independent of profile route availability and does not require re-reading the file.
    public SharingStopResult ChangeSharingStop(SharingStopRequest request)
    {
        lock(gate)
        {
            var job=state.Jobs.Find(j=>j.Id==request.Id && IsLibraryDownload(j)) ??
                throw new FileNotFoundException(I18n.Diagnostic("Select the finished download.", "b921c596935d"));
            if(request.Unlock)
            {
                if(!job.SharingStopped || request.Revision!=job.SharingRevision)
                    throw new IOException(I18n.Diagnostic("Lock has changed. Reload status.", "8519e0576a15"));
                var previous=job.SharingRevision;
                var attempts=job.SharingAttempts;
                job.SharingStopped=false;
                job.SharingRevision++;
                job.SharingAttempts=[];
                try{Storage.Save(state);}
                catch{job.SharingStopped=true;job.SharingRevision=previous;job.SharingAttempts=attempts;throw;}
                return new(false,job.SharingRevision,0,0,0,0,"Lock released. No releases restored.");
            }

            bool Match(string path)=>InShareScope(job,path);
            var pending=approvedShares.Values.Where(g=>g.Job.Id==job.Id || Match(g.Job.File))
                .Select(g=>g.Origin.Id).ToHashSet();
            var ed=state.Ed2kShares.Where(s=>s.Approval?.JobId!=job.Id && !Match(s.Path)).ToList();
            var gn=state.GnutellaShares.Where(s=>s.Approval?.JobId!=job.Id && !Match(s.Path)).ToList();
            int removedEd=state.Ed2kShares.Count-ed.Count,removedGn=state.GnutellaShares.Count-gn.Count;
            job.SharingStopped=true;
            job.SharingRevision++;
            job.TorrentSeedMinutes=0;
            job.TorrentSeedingConfigured=true;
            job.SeedReviewRevision=null;
            state.SharePermits.RemoveAll(p=>p.Origin.JobId==job.Id || pending.Contains(p.Origin.Id));
            foreach(var key in pending)approvedShares.Remove(key);
            state.Ed2kShares=ed;
            state.GnutellaShares=gn;
            int seeds=waitingTorrentSeeds.Remove(job.Id)?1:0;
            if(torrentSeeds.TryGetValue(job.Id,out var direct)){direct.Stop("manual-stop");seeds++;}
            var local=localTorrentSeeds.Values.Where(s=>Match(s.File)).Select(s=>s.Id).ToArray();
            foreach(string id in local)StopLocalTorrentSeed(id);
            torrentSeedResults.Remove(job.Id);

            // State and permit removal are one commit. Always cancel in-memory publishers even on disk faults.
            int nap=0,deliveries=0;
            try{Storage.Save(state);}
            finally
            {
                if(removedEd!=0 && ed2kShareRun is {} run)
                {
                    run.Queue.RevokeUnshared(ed.ToHashSet());
                    if(ed.Count==0 || run.Servers!=null || run.KadNodes!=null)run.Stop.Cancel();
                }
                if(removedGn!=0)_=StopGnutellaSharing();
                nap=openNapServer?.RevokeSharingScope(job.Id,Match)??0;
                foreach(var entry in delivery.Messages().Where(m=>m.Kind=="file" && Match(m.Content)))
                    if(CancelFilePublication(entry.Id))deliveries++;
            }
            return new(true,job.SharingRevision,pending.Count,removedEd+removedGn+nap,seeds+local.Length,deliveries,
                "Locally stopped. Foreign copies and already distributed announcements may remain.");
        }
    }
}

