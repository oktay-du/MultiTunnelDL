namespace MultiTunnelDL.Core;

public sealed record LibraryIndexResult(int Examined, int Indexed, int AlreadyKnown, string[] Unavailable);

public sealed partial class Engine
{
    private readonly SemaphoreSlim contentWork = new(1, 1);
    private readonly HashSet<Task> pendingContent = [];

    private static string Protection(DownloadItem job)
    {
        if (Confidential(job)) return "confidential";
        if (job.Kind == I2pTorrentKind) return "i2p";
        if (job.Kind == "torrent")
        {
            if (job.TorrentSelection != null) return "selection";
            try
            {
                if (TorrentBytes(job) is not { } data || !new Torrent.SeedSource(data, job.TorrentPreferV2).Public)
                    return "private-or-unknown";
            }
            catch (Exception e) when (ContentError(e)) { return "private-or-unknown"; }
        }
        if (!string.IsNullOrEmpty(job.AccountName) || job.JobArchivePasswords is { Length: > 0 } ||
            job.BrowserOrigin is { Mode: not "manual" } || job.BiglyBtProfile is not null) return "restricted";
        return "local";
    }

    private static bool ContentError(Exception e) => e is IOException or UnauthorizedAccessException or
        FormatException or ArgumentException or InvalidOperationException or OverflowException or System.Security.Cryptography.CryptographicException;

    private DownloadItem ContentJob(string id)
    {
        lock (gate)
        {
            var job = state.Jobs.FirstOrDefault(j => j.Id == id && IsLibraryDownload(j));
            return job is null ? throw new FileNotFoundException(I18n.Diagnostic("Select the finished download.", "b921c596935d")) : job with { };
        }
    }

    private DownloadItem CurrentContentJob(DownloadItem copy)
    {
        var current = state.Jobs.FirstOrDefault(j => j.Id == copy.Id && IsLibraryDownload(j));
        if (current == null || current.File != copy.File || current.CompletedAt != copy.CompletedAt ||
            current.Kind != copy.Kind || current.Url != copy.Url || current.TorrentData != copy.TorrentData ||
            current.AccountName != copy.AccountName || current.ContentProof != copy.ContentProof ||
            current.SharingRevision != copy.SharingRevision)
            throw new IOException(I18n.Diagnostic("Order changed. Please check again.", "1bf730eed591"));
        return current;
    }

    // Index outside the scheduler lock. Only explicit, still-valid rules may run after local verification.
    private void ScheduleContentIndex(DownloadItem job)
    {
        if (offlineFixture || lifetime.IsCancellationRequested || !IsLibraryDownload(job) || !job.OwnedOutput) return;
        var copy = job with { };
        var work = Task.Run(async () =>
        {
            try
            {
                var token = lifetime.Token;
                await contentWork.WaitAsync(token).ConfigureAwait(false);
                try
                {
                    lock (gate) CurrentContentJob(copy);
                    var identity = await ContentFiles.Identify(copy, token).ConfigureAwait(false);
                    SaveContent(copy, new(copy.File, identity, DateTimeOffset.UtcNow), token);
                }
                finally { contentWork.Release(); }
                await ApplyCompletedRules(copy.Id,token,copy.SharingRevision).ConfigureAwait(false);
            }
            catch (Exception e) when (ContentError(e) || e is OperationCanceledException)
            { /* The interactive check reports inaccessible, changed and unsupported outputs. */ }
        });
        pendingContent.Add(work);
        _ = work.ContinueWith(t => { lock (gate) pendingContent.Remove(t); }, TaskScheduler.Default);
    }

    private void SaveContent(DownloadItem copy, ContentRecord proof, CancellationToken token)
    {
        lock (gate)
        {
            token.ThrowIfCancellationRequested();
            var current = CurrentContentJob(copy);
            bool fresh=proof.Discovery is { Hits.Length: > 0 } discovery &&
                discovery.Hits.Any(h=>current.ContentProof?.Discovery?.Hits.Any(old=>
                    old.Network==h.Network && old.NetworkId==h.NetworkId && old.Reference==h.Reference)==false ||
                    current.ContentProof?.Discovery==null);
            current.ContentProof = proof;
            try { SaveWithNotice(current,fresh?"match":null); }
            catch { current.ContentProof = copy.ContentProof; throw; }
        }
    }

    public Task<ContentView> InspectContent(ContentRequest request, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        lock (gate)
        {
            var pending=state.Jobs.Find(j=>j.Id==request.Id && !IsLibraryDownload(j));
            if(pending!=null)
            {
                if(request.Search)return FindPending(request,token);
                if(request.ExpectedKey!=null)throw new IOException(I18n.Diagnostic("File not yet complete.", "81eb25489ccb"));
                return Task.FromResult(PendingSnapshot(pending));
            }
        }
        return ReviewContent(request, null, token);
    }

    public async Task<LibraryIndexResult> IndexCompletedContent(CancellationToken cancellation)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellation, lifetime.Token);
        var token = stop.Token;
        string[] jobs;
        lock (gate) jobs = state.Jobs.Where(IsLibraryDownload).Select(j => j.Id).ToArray();
        int indexed = 0, known = 0;
        var failed = new List<string>();
        foreach (string id in jobs)
        {
            await contentWork.WaitAsync(token).ConfigureAwait(false);
            try
            {
                var copy = ContentJob(id);
                if (copy.ContentProof != null) { known++; continue; }
                var identity = await Task.Run(() => ContentFiles.Identify(copy, token), token).ConfigureAwait(false);
                SaveContent(copy, new(copy.File, identity, DateTimeOffset.UtcNow), token);
                indexed++;
            }
            catch (Exception e) when (ContentError(e)) { failed.Add(id); }
            finally { contentWork.Release(); }
        }
        return new(jobs.Length, indexed, known, failed.ToArray());
    }

    public Task<ContentView> LinkContentTorrent(string id, string expectedKey, string metadata, CancellationToken token) =>
        ReviewContent(new(id, expectedKey), metadata, token);

    private async Task<ContentView> ReviewContent(ContentRequest request, string? metadata, CancellationToken cancellation,
        ContentMetadataRequest? remote = null, Func<ContentFinding, string, CancellationToken, Task<byte[]>>? fixture = null)
    {
        if(metadata!=null)RequireNetworkAction("torrent","identity");
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellation, lifetime.Token);
        var token = stop.Token;
        await contentWork.WaitAsync(token).ConfigureAwait(false);
        try
        {
            return await Task.Run(async () =>
            {
                var job = ContentJob(request.Id);
                var identity = await ContentFiles.Identify(job, token);
                string protection = Protection(job);
                var previous = job.ContentProof;
                if (previous != null && previous.Identity.Key != identity.Key) protection = "changed";
                if (request.ExpectedKey is not null && request.ExpectedKey != identity.Key)
                    throw new IOException(I18n.Diagnostic("The tested bytes have changed.", "2e1b43a56f13"));
                if ((request.Search || metadata != null || remote != null) && (protection != "local" || request.ExpectedKey == null))
                    throw new IOException(I18n.Diagnostic("Check the local file first, only unchanged, unprotected jobs are allowed.", "b07950754eec"));
                var warnings = new List<string>();
                var hits = new List<ContentFinding>();
                string origin = ContentNetwork(job.Kind, job.Url);
                var checkedAt = DateTimeOffset.UtcNow;
                if (protection == "local")
                {
                    try
                    {
                        string? originalHash = await ConfirmOrigin(job, identity, token);
                        hits.Add(new(origin, job.SearchSource ?? "Original source", QueryFor(job), "original", originalHash,
                            PublicReference(job, originalHash), checkedAt, job.Id));
                    }
                    catch (Exception e) when (!request.Search && metadata == null && remote == null && ContentError(e))
                    {
                        protection = "changed";
                        warnings.Add("Origin identifier or unit verification failed.");
                    }
                    if (protection == "local") await FindLibraryCopies(job, identity, hits, warnings, token);
                }
                else warnings.Add(protection == "changed" ? "Changed bytes. Previous links and release actions are blocked." :
                    "Protected or incomplete origin. Only local identity, no disclosure.");
                ContentTorrent? torrent = null;
                // A second download of the same bytes may reuse a public metainfo file.
                // Always repeat the piece check with this job's bytes and never inherit permissions.
                var knownTorrent = previous?.Torrent;
                if (protection == "local" && knownTorrent == null && metadata == null)
                {
                    lock (gate)
                        knownTorrent = state.Jobs.Where(j => IsLibraryDownload(j) && j.Id != job.Id &&
                                j.ContentProof?.Identity.Key == identity.Key && j.ContentProof.Torrent != null &&
                                Protection(j) == "local").Select(j => j.ContentProof!.Torrent).FirstOrDefault();
                }
                if (protection == "local" && (metadata ?? knownTorrent?.Path) is { } path)
                {
                    try
                    {
                        if (metadata == null && knownTorrent?.Stored is { } saved)
                        {
                            string verified = await VerifyContentPieces(job.File, identity, saved, knownTorrent.InfoHash.Length == 64, token);
                            torrent = knownTorrent with { InfoHash = verified };
                        }
                        else torrent = await ValidateContentTorrent(job.File, identity, path, token);
                        if (metadata == null && torrent.InfoHash != knownTorrent!.InfoHash)
                            throw new IOException(I18n.Diagnostic("The metadata now points to another swarm.", "bdb6876cd644"));
                    }
                    catch (Exception e) when (metadata == null && ContentError(e))
                    {
                        torrent = null;
                        warnings.Add("Linked torrent file no longer valid.");
                        hits.Add(new("torrent", "Metadata", "Test failed", "stale", null, null, checkedAt));
                    }
                }
                var query = QueryFor(job);
                var discovery = protection == "local" && previous?.Discovery?.Query == query ? previous.Discovery : null;
                if (request.Search) discovery = await DiscoverContent(job, identity, token);
                if (remote != null)
                    (discovery, torrent) = await ReviewFindings(remote, job, identity, discovery, torrent, fixture, warnings, token);
                if (torrent != null)
                    hits.Add(new("torrent", "Linked metadata", Path.GetFileName(torrent.Path), "pieces",
                        torrent.InfoHash, MagnetFor(torrent.InfoHash), checkedAt));
                bool expired = discovery != null && DateTimeOffset.UtcNow - discovery.At > TimeSpan.FromMinutes(10);
                if (discovery != null) hits.AddRange(discovery.Hits.Select(f =>
                    expired ? f with { Evidence = "stale", Reference = null, ReviewId = null } :
                    f.Network == "torrent" && f.NetworkId != null && f.NetworkId == torrent?.InfoHash && f.Evidence == "candidate"
                        ? f with { Evidence = "pieces", ReviewId = null } : f));
                if (protection != "changed")
                    SaveContent(job, new(job.File, identity, checkedAt, discovery, torrent ?? previous?.Torrent), token);
                if (expired) warnings.Add("The search results are older than ten minutes.");
                var slots = BuildContentSlots(job, identity, origin, protection, hits, expired ? null : discovery);
                return new ContentView(job.Id, query, TaskCategory(job), [.. job.ContentTags ?? []], protection,
                    identity, checkedAt, query, slots, warnings.Distinct().ToArray());
            }, token).ConfigureAwait(false);
        }
        finally { contentWork.Release(); }
    }

    private static string MagnetFor(string hash) => hash.Length == 40 ? "magnet:?xt=urn:btih:" + hash :
        "magnet:?xt=urn:btmh:1220" + hash;

    private static string? PublicReference(DownloadItem job, string? id)
    {
        if (job.Kind == "torrent" && id != null) return MagnetFor(id);
        if (job.Kind == "ed2k" && id != null)
            return new Ed2kFileHash(QueryFor(job), job.Bytes, id, null, null).Link;
        if (job.Kind is "gnutella" or "ares" && id?.Length == 40)
            return "urn:sha1:" + Gnutella.EncodeSha1(Convert.FromHexString(id));
        if (job.Kind == "http" && Uri.TryCreate(job.Url, UriKind.Absolute, out var uri) && uri.Scheme == "https" &&
            uri.UserInfo.Length == 0 && uri.Query.Length == 0 && uri.Fragment.Length == 0) return uri.AbsoluteUri;
        return null;
    }

    private static async Task<string?> ConfirmOrigin(DownloadItem job, ContentIdentity identity, CancellationToken token)
    {
        if (job.Kind == "usenet" && job.NzbData is { } nzb)
            return ArticleIdentity(Convert.FromBase64String(nzb));
        if (job.Kind == "torrent" && TorrentBytes(job) is { } data)
            return await VerifyContentPieces(job.File, identity, data, job.TorrentPreferV2, token);
        if (job.Kind == "gnutella")
        {
            var source = Gnutella.Parse(job.Url);
            if (source.Size != identity.Length || source.Digest != identity.Files.Single().Sha1)
                throw new IOException(I18n.Diagnostic("Gnutella identifier does not fit the file.", "a87335d9517f"));
            return source.Digest;
        }
        if (job.Kind == "ares")
        {
            var source = AresDownload.Describe(job.Url, requirePeer: false);
            if (source.Size != identity.Length || !source.Sha1.Equals(identity.Files.Single().Sha1, StringComparison.OrdinalIgnoreCase))
                throw new IOException(I18n.Diagnostic("Ares identifier does not match the file.", "21dec59c2775"));
            return source.Sha1;
        }
        if (job.Kind == "ed2k")
        {
            var link = Ed2kFile.Parse(job.Url);
            var file = identity.Files.Single();
            if (link.Size != file.Length || !(link.Digest.Equals(file.Ed2k, StringComparison.OrdinalIgnoreCase) ||
                link.Digest.Equals(file.LegacyEd2k, StringComparison.OrdinalIgnoreCase)))
                throw new IOException(I18n.Diagnostic("File does not match the original eD2k identifier.", "888f325afc6d"));
            return link.Digest;
        }
        return null;
    }

    private async Task FindLibraryCopies(DownloadItem job, ContentIdentity identity, List<ContentFinding> hits,
        List<string> warnings, CancellationToken token)
    {
        DownloadItem[] candidates;
        lock (gate) candidates = state.Jobs.Where(j => j.Id != job.Id && IsLibraryDownload(j) &&
            (j.Bytes == identity.Length || j.Total == identity.Length || j.ContentProof?.Identity.Length == identity.Length ||
             j.Bytes <= 0 || identity.Package && j.Kind is "torrent" or "usenet")).Select(j => j with { }).ToArray();
        foreach (var other in candidates)
        {
            token.ThrowIfCancellationRequested();
            if (Protection(other) != "local") continue;
            var network = ContentNetwork(other.Kind, other.Url);
            bool known = other.ContentProof?.Identity.Key == identity.Key;
            try
            {
                string path = LocalShareFiles.ValidatePath(other.File);
                if (Directory.Exists(path) != identity.Package || !identity.Package && new FileInfo(path).Length != identity.Length)
                {
                    if (known) throw new IOException();
                    continue;
                }
                var copy = await ContentFiles.Identify(other, token);
                if (copy.Key != identity.Key)
                {
                    if (known) throw new IOException();
                    if (QueryFor(job).Equals(QueryFor(other), StringComparison.OrdinalIgnoreCase))
                        hits.Add(new(network, "Library", QueryFor(other), "different", null, null, DateTimeOffset.UtcNow, other.Id));
                    continue;
                }
                if (other.ContentProof is { } saved && saved.Identity.Key != copy.Key) throw new IOException();
                var networkId = await ConfirmOrigin(other, copy, token);
                lock (gate) CurrentContentJob(other);
                hits.Add(new(network, other.SearchSource ?? "Library", QueryFor(other),
                    "verified", networkId, PublicReference(other, networkId), DateTimeOffset.UtcNow, other.Id));
            }
            catch (Exception e) when (ContentError(e))
            {
                if (known || other.Kind == "torrent")
                {
                    warnings.Add("At least one comparison file is no longer testable.");
                    hits.Add(new(network, "Library", QueryFor(other), "stale", null, null, DateTimeOffset.UtcNow, other.Id));
                }
            }
        }
    }

    private static async Task<ContentTorrent> ValidateContentTorrent(string source, ContentIdentity identity,
        string path, CancellationToken token)
    {
        if (!path.EndsWith(".torrent", StringComparison.OrdinalIgnoreCase)) throw new FormatException("Select a .torrent file.");
        await using var input = LocalShareFiles.Open(path);
        var data = await Torrent.ReadBounded(input, Torrent.MaxMetadata, token).ConfigureAwait(false);
        return new(input.Name, await VerifyContentPieces(source, identity, data, false, token).ConfigureAwait(false));
    }

    private static async Task<string> VerifyContentPieces(string source, ContentIdentity identity, byte[] bytes,
        bool preferV2, CancellationToken token)
    {
        var seed = new Torrent.SeedSource(bytes, preferV2);
        if (!seed.Public || seed.PayloadLength != identity.Length) throw new IOException(I18n.Diagnostic("Not a suitable public torrent.", "bbe44b797b4b"));
        var info = Torrent.LocalMetadata(bytes, preferV2).FileList;
        if (identity.Package && !info.Files.Select(f => (Name: f.Path.Replace('\\', '/'), f.Length)).OrderBy(f => f.Name, StringComparer.Ordinal)
            .SequenceEqual(identity.Files.Select(f => (f.Name, f.Length))))
            throw new IOException(I18n.Diagnostic("Torrent and package have different file lists.", "72f71483f95c"));
        await seed.Verify(source, token).ConfigureAwait(false);
        return info.InfoHash;
    }
}
