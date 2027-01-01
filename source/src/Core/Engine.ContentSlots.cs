namespace MultiTunnelDL.Core;

public sealed record ContentShareResult(string Network, string Status, int Added, string Detail);

public sealed partial class Engine
{
    public async Task<string> ReviewedTorrentPath(string id, string expectedKey, CancellationToken token)
    {
        RequireNetworkAction("torrent","export");
        var view = await InspectContent(new(id, expectedKey), token).ConfigureAwait(false);
        var job = ContentJob(id);
        if (view.Protection != "local" || job.ContentProof?.Torrent is not { } link ||
            !view.Slots.Single(s => s.Id == "torrent").Findings.Any(f => f.Evidence == "pieces" && f.NetworkId == link.InfoHash))
            throw new IOException(I18n.Diagnostic("No valid swarm metadata linked.", "71aeba1c24ff"));
        if (link.Stored != null) throw new IOException(I18n.Diagnostic("Metadata stored on the job does not have a file path.", "579cf8133677"));
        return link.Path;
    }

    public async Task<string> SeedContentTorrent(ContentView reviewed, string source, string route, int minutes, int uploadKiB,
        CancellationToken token,string? accepted=null)
    {
        RequireNetworkAction("torrent","offer");
        var expected = reviewed.Slots.Single(s => s.Id == "torrent").Findings.FirstOrDefault(f => f.Evidence == "pieces")?.NetworkId;
        var view = await InspectContent(new(reviewed.JobId, reviewed.Identity.Key), token).ConfigureAwait(false);
        var job = ContentJob(reviewed.JobId);
        lock(gate)RequireShareTarget(job,"torrent");
        if (view.Protection != "local" || job.File != source || job.ContentProof?.Torrent is not { } link ||
            link.InfoHash != expected || job.ContentProof.Identity.Key != reviewed.Identity.Key ||
            view.Slots.Single(s => s.Id == "torrent").Action != "seed")
            throw new IOException(I18n.Diagnostic("Swarm or release modified. Check again.", "5b55ba8faa67"));
        byte[]? data = link.Stored;
        if (data == null)
        {
            await using var stream = LocalShareFiles.Open(link.Path);
            data = await Torrent.ReadBounded(stream, Torrent.MaxMetadata, token).ConfigureAwait(false);
        }
        bool v2 = expected.Length == 64;
        if (Torrent.LocalMetadata(data, v2).FileList.InfoHash != expected)
            throw new IOException(I18n.Diagnostic("The torrent file has been exchanged.", "fe50fe412c72"));
        return await SeedLocalSharing(link.Path, source, route, minutes, uploadKiB, false, token, data, v2, job,accepted).ConfigureAwait(false);
    }

    public async Task CreateContentTorrent(string id, string expectedKey, string destination, CancellationToken token)
    {
        RequireNetworkAction("torrent","export");
        await torrentCreation.WaitAsync(token).ConfigureAwait(false);
        var handles = new List<FileStream>();
        try
        {
            var job = ContentJob(id);
            if (job.ContentProof?.Identity is not { } known || known.Key != expectedKey || job.ContentProof.Path != job.File)
                throw new IOException(I18n.Diagnostic("Check again locally.", "db1734fc1f60"));
            foreach (var item in known.Files)
            {
                token.ThrowIfCancellationRequested();
                string path = known.Package ? Path.Combine(job.File, item.Name) : job.File;
                handles.Add(LocalShareFiles.Open(path));
            }
            var view = await InspectContent(new(id, expectedKey), token).ConfigureAwait(false);
            if (view.Slots.Single(s => s.Id == "torrent").Action != "create")
                throw new IOException(I18n.Diagnostic("First look for suitable swarms and check the hits.", "78043a1184f2"));
            await CreateTorrent(job.File, destination, [], false, token,
                expectedFiles: handles.Select(h => h.Name).ToArray()).ConfigureAwait(false);
            await LinkContentTorrent(id, expectedKey, destination, token).ConfigureAwait(false);
        }
        finally
        {
            foreach (var handle in handles) handle.Dispose();
            torrentCreation.Release();
        }
    }

    private readonly SemaphoreSlim torrentCreation = new(1, 1);

    private static string GnutellaId(ContentMember file) => Gnutella.EncodeSha1(Convert.FromHexString(file.Sha1));

    private bool ContentListed(string id, ContentMember file) => id switch
    {
        "ed2k" => state.Ed2kShares.Any(s => s.Size == file.Length &&
            (s.Digest.Equals(file.Ed2k, StringComparison.OrdinalIgnoreCase) || s.Digest.Equals(file.LegacyEd2k, StringComparison.OrdinalIgnoreCase))),
        "gnutella" => state.GnutellaShares.Any(s => s.Size == file.Length && s.Sha1 == GnutellaId(file)),
        "opennap" => openNapServer?.Status().Shares.Any(s => s.Size == file.Length && s.Hash.Equals(file.Md5, StringComparison.OrdinalIgnoreCase)) == true,
        _ => false
    };

    private ContentSlot[] BuildContentSlots(DownloadItem job, ContentIdentity identity, string origin, string protection,
        List<ContentFinding> hits, ContentDiscovery? discovery)
    {
        var targets = ContentNetworks.ToList();
        if (targets.All(n => n.Id != origin)) targets.Insert(0, (origin, origin.ToUpperInvariant()));
        var slots = new List<ContentSlot>();
        lock (gate)
        {
            var configuredSearches=ConfiguredSlotSearches();
            var incoming=PeerIngressStatus();
            foreach (var (id, title) in targets.OrderByDescending(n => n.Id == origin))
            {
                var findings = hits.Where(h => h.Network == id).ToArray();
                bool original = id == origin;
                bool linked = findings.Any(h => h.Evidence is "verified" or "pieces" or "original");
                bool uncertain = findings.Any(h => h.Evidence is "identifier" or "candidate" or "stale" or "articles");
                string search = discovery?.Status.GetValueOrDefault(id) ?? "unchecked";
                string status = original ? "original" : linked ? "verified" : uncertain ? "review" : "waiting";
                string detail = original ? "Original source · Complete" : linked ? "Bytelike in the Library" :
                    uncertain ? "Checking for hits" : search == "complete" ? "No suitable hit in the search" :
                    search == "incomplete" ? "Search incomplete" : "Not yet tested";
                string? action = null;
                if (protection != "local")
                {
                    status = protection == "changed" ? "changed" : "protected";
                    detail = original ? "Origin · Locally only" : "Transfer blocked";
                }
                else if (id == "usenet" && findings.Any(f => f.Evidence == "articles"))
                {
                    var sets = findings.Where(f => f.NetworkId != null && f.Evidence is "articles" or "original" or "verified")
                        .GroupBy(f => f.NetworkId).ToArray();
                    int refs = sets.Sum(g => g.Count());
                    int unknown = findings.Count(f => f.Evidence == "candidate");
                    detail = (original ? "Original · " : "") + $"{refs} Supporting documents · {sets.Length} Articles" +
                        (unknown > 0 ? $" · {unknown} offen" : "");
                }
                else if (id == "torrent")
                {
                    var activeRuns = findings.Where(f => f.Evidence is "original" or "verified" && f.JobId != null)
                        .Select(f => f.JobId!).Concat(localTorrentSeeds.Values.Where(s => s.Kind == "torrent" &&
                            (string.Equals(s.File, job.File, StringComparison.OrdinalIgnoreCase) ||
                             torrentSeeds.ContainsKey(s.Id) && TorrentBytes(s) is { } data &&
                             findings.Any(f => f.Evidence == "pieces" && f.NetworkId == Torrent.LocalMetadata(data, s.TorrentPreferV2).FileList.InfoHash))).Select(s => s.Id))
                        .Select(key => torrentSeeds.GetValueOrDefault(key)).OfType<SeedRun>().ToArray();
                    if (activeRuns.Any(r => r.BytesVerified && !r.Cancellation.IsCancellationRequested))
                    { status = "seeding"; detail = "Seeding is running"; }
                    else if (activeRuns.Length > 0) { status = "checking"; detail = "Wait for the route and the piece check"; }
                    else if (linked) { action = "seed"; detail = "Existing swarm seeds"; }
                    else if (search == "complete" && !uncertain && identity.Length > 0)
                    { action = "create"; detail = "Not a suitable hit · create torrent"; }
                    else { action = "link"; detail = uncertain ? "Checking the hit metadata" : "Assign existing .torrent"; }
                }
                else if (id is "ed2k" or "gnutella" or "opennap")
                {
                    var files = identity.Files.DistinctBy(f => (f.Length, f.Sha256)).ToArray();
                    int count = files.Count(f => ContentListed(id, f));
                    if (count == files.Length)
                    {
                        bool active = id == "opennap" || id == "gnutella" && gnutellaSharingStatus.Phase == "serving" &&
                            files.All(f => gnutellaSharing?.Offered.Any(s => s.File.Size == f.Length && s.File.Sha1 == GnutellaId(f)) == true);
                        status = active ? "sharing" : "listed";
                        detail = active ? "Released" : "Check the release list · Service";
                        if (id == "ed2k" && ed2kShareStatus.Running && ed2kShareRun?.Stop.IsCancellationRequested == false)
                        {
                            bool AllPublished(string phase) => files.All(f => ed2kShareStatus.Publications.Any(p =>
                                p.Phase == phase && p.Digest.Equals(f.Ed2k, StringComparison.OrdinalIgnoreCase)));
                            if (AllPublished("source-observed")) { detail = "Confirmed as Kad source"; status = "sharing"; }
                            else if (AllPublished("offer-sent")) { detail = "Reported to server · unconfirmed"; status = "offered"; }
                        }
                        if (id != "opennap") action = "manage";
                    }
                    else if (id == "opennap" && openNapServer == null)
                        detail = "Your own server not started";
                    else
                    {
                        action = "share";
                        detail = count > 0 ? $"{count}/{files.Length} In the release list" :
                            linked || findings.Any(h => h.Evidence == "identifier") ? "Release as another source" : "Prepare for release";
                    }
                }
                else if (!linked && !uncertain)
                {
                    detail = id switch
                    {
                        "winmx" => "Waits for a WPN upload",
                        "ares" or "fasttrack" => "Waits · Publication pending",
                        "usenet" => "Own posting required",
                        "torrent-i2p" => "Separate I2P release",
                        "ftp" or "https" => "No upload destination",
                        _ => detail
                    };
                }
                if (PrivateTarget(job,id) && action is "share" or "create" or "seed")
                {action=null;detail=job.SharingStopped?"Transfer stopped":"Release Rule · Private";status="blocked";}
                bool permitIdentity=NetworkPermits(state.Settings,id,"identity");
                bool permitExport=NetworkPermits(state.Settings,id,"export");
                bool permitOffer=NetworkPermits(state.Settings,id,"offer");
                if(!permitExport) findings=Array.ConvertAll(findings,f=>f with {Reference=null,NetworkId=permitIdentity?f.NetworkId:null});
                if (action is "share" or "seed" && !permitOffer || action=="create" && !permitExport || action=="link" && !permitIdentity)
                { action=null; detail="Blocked in network functions"; }
                var entry=new ContentSlot(id,title,original,status,detail,search,findings,action);
                slots.Add(entry with {Capabilities=SlotActions(entry,configuredSearches,incoming,protection!="changed",discovery?.At),
                    Publication=protection=="local" ? Activity(job,identity,id,true) : null});
            }
        }
        return slots.ToArray();
    }

    // The UI must show the exact list and ask for explicit confirmation before calling this method.
    // No starts, server changes, retries on another route or automatic Usenet postings.
    public Task<ContentShareResult[]> PrepareContentShares(string id,string expectedKey,string[] targets,
        CancellationToken cancellation,string? accepted=null,bool? recovery=null)=>PrepareContentSharesCore(id,expectedKey,targets,null,cancellation,accepted,recovery);

    private async Task<ContentShareResult[]> PrepareContentSharesCore(string id,string expectedKey,string[] targets,
        PendingShare? grant,CancellationToken cancellation,string? accepted=null,bool? recovery=null,SharingRule[]? automatic=null,long? expectedRevision=null)
    {
        expectedRevision??=grant?.Job.SharingRevision??ContentJob(id).SharingRevision;
        if (targets.Length == 0 || targets.Any(t => t is not ("ed2k" or "gnutella" or "opennap")))
            throw new FormatException(I18n.Diagnostic("Select at least one supported release destination.", "bce341c55e09"));
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token, cancellation);
        var token = stop.Token;
        await contentWork.WaitAsync(token).ConfigureAwait(false);
        var streams = new List<FileStream>();
        try
        {
            var job = ContentJob(id);
            if(job.SharingRevision!=expectedRevision)throw new IOException(I18n.Diagnostic("Release was temporarily stopped.", "d7106ba350b5"));
            if (job.ContentProof is not { } proof || proof.Identity.Key != expectedKey || proof.Path != job.File ||
                Protection(job) != "local") throw new IOException(I18n.Diagnostic("No suitable local exam.", "1c5e3aa6396f"));
            if (proof.Identity.Files.Length > 200) throw new IOException(I18n.Diagnostic("Share a maximum of 200 files at once.", "8fcf8b4a1f55"));
            foreach (var member in proof.Identity.Files)
            {
                string path = proof.Identity.Package ? Path.Combine(job.File, member.Name) : job.File;
                streams.Add(LocalShareFiles.Open(path));
            }
            var identity = await ContentFiles.Identify(job, token).ConfigureAwait(false);
            if (identity.Key != expectedKey) throw new IOException(I18n.Diagnostic("Modified file. Nothing shared.", "10af1a8b4dff"));
            await ConfirmOrigin(job, identity, token).ConfigureAwait(false);
            accepted=grant?.Accepted??accepted;
            var batch=FromManifest(job,identity);
            await CheckReleaseIntegrity(batch,token).ConfigureAwait(false);
            lock(gate)EnforceRelease(batch,accepted);
            RecordShareAttempt(id,expectedKey,targets,"prepared","Examination completed · Release is prepared");
            if(targets.Any(target=>AllowsNetworkAction(target,"offer") && !PrivateTarget(job,target)))
                await PrepareReleaseHelpers(job,identity,token,recovery).ConfigureAwait(false);
            var results = new List<ContentShareResult>();
            foreach (string target in targets.Distinct())
            {
                token.ThrowIfCancellationRequested();
                int added = 0;
                try
                {
                    var policy=automatic?.Single(r=>r.Target==target);
                    string[] paths;
                    lock (gate)
                    {
                        RequireShareTarget(CurrentContentJob(job),target,policy);
                        if(grant!=null)CheckGrant(grant);
                        if(Protection(CurrentContentJob(job))!="local")throw new IOException(I18n.Diagnostic("Release blocked.", "f3bd8a873fd0"));
                        paths = identity.Files.Zip(streams).DistinctBy(p => (p.First.Sha256, p.First.Length))
                            .Where(p => !ContentListed(target, p.First)).Select(p => p.Second.Name).ToArray();
                        if (target == "ed2k" && state.Ed2kShares.Any(s => paths.Contains(s.Path, StringComparer.OrdinalIgnoreCase)) ||
                            target == "gnutella" && state.GnutellaShares.Any(s => paths.Contains(s.Path, StringComparer.OrdinalIgnoreCase)))
                            throw new IOException(I18n.Diagnostic("Check the modified release separately first.", "ad6da497eb64"));
                        if (target == "opennap" && (paths.Select(Path.GetFileName).Distinct(StringComparer.OrdinalIgnoreCase).Count() != paths.Length ||
                            openNapServer?.Status().Shares.Any(s => paths.Any(p => Path.GetFileName(p).Equals(s.Name, StringComparison.OrdinalIgnoreCase))) == true))
                            throw new IOException(I18n.Diagnostic("Name conflict on the OpenNap server.", "0e7dc0095c35"));
                    }
                    if (paths.Length > 0)
                    {
                        added=await CommitContentTarget(job,identity,target,paths,grant,token,batch,accepted,policy).ConfigureAwait(false);
                    }
                    results.Add(new(target, added == 0 ? "existing" : target == "opennap" ? "sharing" : "listed", added,
                        added == 0 ? "Already registered" : target == "opennap" ? "Released on your own server" : "Entered in release list"));
                }
                catch (Exception e) when (ContentError(e))
                { results.Add(new(target, added > 0 ? "partial" : "failed", added, e.Message)); }
            }
            foreach(var item in results)
                RecordShareAttempt(id,expectedKey,[item.Network],item.Status switch {"sharing"=>"announced","failed"=>"failed",_=>"listed"},
                    item.Status=="failed"?"Target not available or release refused":item.Detail);
            return results.ToArray();
        }
        catch(OperationCanceledException)
        {
            RecordShareAttempt(id,expectedKey,targets,"paused","Preparation terminated");
            throw;
        }
        catch(Exception error) when(ContentError(error))
        {
            RecordShareAttempt(id,expectedKey,targets,"blocked",error is ReleaseReviewNeeded?
                "Current test result or confirmation missing":"Testing and release condition failed");
            throw;
        }
        finally
        {
            foreach (var stream in streams) stream.Dispose();
            contentWork.Release();
        }
    }
}
