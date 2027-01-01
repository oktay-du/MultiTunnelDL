using System.Security.Cryptography;
using System.Text.Json;

namespace MultiTunnelDL.Core;

public sealed record I2pSeedHistoryEntry(string Id, string TaskId, string Name, bool Local, I2pSeedRunReceipt Run);
public sealed record I2pSeedHistoryPage(I2pSeedHistoryEntry[] Items, int Offset, int Limit, int Total, bool HistoryWriteFailed)
{
    public string? Revision { get; init; }
    public int? NextOffset { get; init; }
}
public sealed record I2pSeedHistoryQuery(string? TaskId = null, int Offset = 0, int Limit = 50,
    string? Origin = null, string? Outcome = null, string? ExpectedRevision = null);
public sealed class I2pSeedHistoryChangedException(string revision) : IOException(I18n.Diagnostic("I2P seeding history has changed. Get the first page again.", "6746ee30bbc8"))
{
    public string CurrentRevision { get; } = revision;
}

public sealed partial class Engine
{
    private const int I2pSeedHistoryLimit = 128;
    private bool i2pSeedHistoryWriteFailed;
    private readonly OpenI2pSeedSession? i2pSeedFixture;

    public I2pSeedHistoryPage I2pSeedHistory(string? taskId = null, int offset = 0, int limit = 50)
    {
        lock (gate) return ReadI2pSeedHistory(state, taskId, offset, limit, i2pSeedHistoryWriteFailed);
    }

    public static I2pSeedHistoryPage GetSavedI2pSeedHistory(string? taskId = null, int offset = 0, int limit = 50) =>
        ReadI2pSeedHistory(Storage.Read(), taskId, offset, limit, failed: false);

    public I2pSeedHistoryPage QueryI2pSeedHistory(I2pSeedHistoryQuery query)
    {
        lock (gate) return ReadI2pSeedHistory(state, query, i2pSeedHistoryWriteFailed);
    }

    internal static I2pSeedHistoryPage QuerySavedI2pSeedHistory(I2pSeedHistoryQuery query) =>
        ReadI2pSeedHistory(Storage.Read(), query, failed: false);

    public I2pSeedHistoryEntry I2pSeedReceipt(string id)
    {
        lock (gate) return FindI2pSeedReceipt(state, id);
    }

    internal static I2pSeedHistoryEntry SavedI2pSeedReceipt(string id) => FindI2pSeedReceipt(Storage.Read(), id);

    internal static I2pSeedHistoryEntry FindI2pSeedReceipt(State saved, string id)
    {
        if (Guid.TryParseExact(id, "N", out var parsed)) id = parsed.ToString("N");
        else if (!id.StartsWith("previous-", StringComparison.Ordinal) || id.Length is <= 9 or > 73 ||
            !id.All(character => char.IsAsciiLetterOrDigit(character) || character is '-' or '_'))
            throw new FormatException(I18n.Diagnostic("Indicate a run identifier from the I2P seeding course.", "87199c7c6135"));
        if (I2pSeedHistoryEntries(saved).FirstOrDefault(item => item.Id == id) is { } entry)
            return CopyI2pSeedHistoryEntry(entry);
        var job = saved.Jobs.Find(item => item.Kind == I2pTorrentKind && item.I2pLastSeedRun?.RunId == id);
        if (job?.I2pLastSeedRun is { } run)
            return CopyI2pSeedHistoryEntry(new(id, job.Id, TaskName(job), false, run));
        throw new FileNotFoundException(I18n.Diagnostic("The I2P seeding document is not stored.", "1a7d848b2b04"));
    }

    internal static I2pSeedHistoryPage ReadI2pSeedHistory(State saved, string? taskId, int offset, int limit, bool failed) =>
        ReadI2pSeedHistory(saved, new(taskId, offset, limit), failed);

    internal static I2pSeedHistoryPage ReadI2pSeedHistory(State saved, I2pSeedHistoryQuery query, bool failed)
    {
        string? task = query.TaskId?.Trim();
        string? origin = query.Origin?.Trim().ToLowerInvariant();
        string? outcome = query.Outcome?.Trim().ToLowerInvariant();
        if (query.Offset < 0 || query.Limit is < 1 or > I2pSeedHistoryLimit || task is { Length: > 64 } || task?.Any(char.IsControl) == true)
            throw new FormatException(I18n.Diagnostic("Enter a job identifier, a non-negative start index and a limit of 1 to 128.", "85d7c891cbb4"));
        if (origin is not (null or "" or "local" or "download")) throw new FormatException(I18n.Diagnostic("Select local or download as your origin.", "8d99896deef5"));
        if (outcome?.Length > 40 || outcome?.Any(value => !char.IsAsciiLetterOrDigit(value) && value != '-') == true)
            throw new FormatException(I18n.Diagnostic("Enter a valid result code for the seeding history.", "569413945645"));
        if (query.ExpectedRevision is { } expected && (expected.Length != 64 || !expected.All(Uri.IsHexDigit)))
            throw new FormatException(I18n.Diagnostic("Enter the version from the I2P seeding gradient.", "f414e8470202"));
        var matches = I2pSeedHistoryEntries(saved).Where(entry => (string.IsNullOrEmpty(task) || entry.TaskId == task) &&
                (origin is null or "" || entry.Local == (origin == "local")) &&
                (string.IsNullOrEmpty(outcome) || entry.Run.Outcome.Equals(outcome, StringComparison.OrdinalIgnoreCase)))
            .OrderByDescending(entry => entry.Run.FinishedAt).ThenBy(entry => entry.Id, StringComparer.Ordinal).ToArray();
        string revision = Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
        { Task = Empty(task), Origin = Empty(origin), Outcome = Empty(outcome), Runs = matches }, Storage.Json)));
        if (query.ExpectedRevision is { } reviewed && !revision.Equals(reviewed, StringComparison.OrdinalIgnoreCase))
            throw new I2pSeedHistoryChangedException(revision);
        var page = matches.Skip(query.Offset).Take(query.Limit).Select(CopyI2pSeedHistoryEntry).ToArray();
        return new(page, query.Offset, query.Limit, matches.Length, failed)
        {
            Revision = revision, NextOffset = query.Offset < matches.Length - page.Length ? query.Offset + page.Length : null
        };

        static string? Empty(string? value) => string.IsNullOrEmpty(value) ? null : value;
    }

    private static IEnumerable<I2pSeedHistoryEntry> I2pSeedHistoryEntries(State saved) => saved.I2pSeedHistory.Concat(
        saved.Jobs.Where(job => job.Kind == I2pTorrentKind && job.I2pLastSeedRun is { RunId: null })
            .Select(job => new I2pSeedHistoryEntry("previous-" + job.Id, job.Id, TaskName(job), false, job.I2pLastSeedRun!)));

    private static I2pSeedHistoryEntry CopyI2pSeedHistoryEntry(I2pSeedHistoryEntry entry) =>
        entry with { Run = CopyI2pSeedReceipt(entry.Run)! };

    public LocalTorrentSeed[] I2pTorrentSeeds()
    {
        lock (gate)
            return localTorrentSeeds.Values.Concat(state.Jobs)
                .Where(job => job.Kind == I2pTorrentKind && job.Status == "Finished")
                .Select(job => new LocalTorrentSeed(job.Id, TaskName(job), SeedStatus(job), job.Kind)).ToArray();
    }

    public static LocalTorrentSeed[] GetSavedI2pTorrentSeeds() => Storage.Read().Jobs
        .Where(job => job.Kind == I2pTorrentKind && job.Status == "Finished")
        .Select(job => new LocalTorrentSeed(job.Id, TaskName(job), SavedI2pSeedStatus(job), job.Kind)).ToArray();

    public static TorrentSeedingView GetSavedI2pTorrentSeeding(string id)
    {
        var job = Storage.Read().Jobs.Find(item => item.Id == id && item.Kind == I2pTorrentKind)
            ?? throw new FormatException(I18n.Diagnostic("I2P torrent job is missing.", "186b71cec67d"));
        return SavedI2pSeedStatus(job);
    }

    private static TorrentSeedingView SavedI2pSeedStatus(DownloadItem job) =>
        new(job.TorrentSeedMinutes, job.TorrentUploadLimitKiB, false, "Stored I2P seeding status", null, 0,
            job.TorrentSeedRatioPercent)
        {
            I2pLastRun = CopyI2pSeedReceipt(job.I2pLastSeedRun),
            I2pLastRunSaved = job.I2pLastSeedRun is null ? null : true
        };

    private static I2pSeedRunReceipt? CopyI2pSeedReceipt(I2pSeedRunReceipt? receipt) =>
        receipt is null ? null : receipt with
        {
            Trackers = [.. receipt.Trackers],
            Dht = receipt.Dht is { } latest ? CopyPublication(latest) : null,
            DhtRounds = receipt.DhtRounds.Select(CopyPublication).ToArray()
        };

    private static I2pSeedPublicationStatus CopyPublication(I2pSeedPublicationStatus publication) =>
        publication with { Announcements = [.. publication.Announcements] };

    public TorrentSeedingView I2pTorrentSeeding(string id)
    {
        lock (gate)
        {
            RequireI2pSeedJob(id, includeLocal: true);
            return TorrentSeeding(id);
        }
    }

    public TorrentSeedingView ConfigureI2pTorrentSeeding(string id, int minutes, int uploadKiB, int? ratioPercent = null)
    {
        lock (gate)
        {
            RequireI2pSeedJob(id, includeLocal: false);
            return ConfigureTorrentSeeding(id, minutes, uploadKiB, ratioPercent);
        }
    }

    public bool StopLocalI2pTorrentSeed(string id)
    {
        lock (gate)
        {
            if (localTorrentSeeds.GetValueOrDefault(id)?.Kind != I2pTorrentKind) return false;
            StopLocalTorrentSeed(id);
            return true;
        }
    }

    private void RequireI2pSeedJob(string id, bool includeLocal)
    {
        var job = includeLocal ? localTorrentSeeds.GetValueOrDefault(id) : null;
        if ((job ?? state.Jobs.Find(item => item.Id == id))?.Kind != I2pTorrentKind)
            throw new FormatException(I18n.Diagnostic("I2P torrent job is missing.", "186b71cec67d"));
    }

    private bool SaveI2pSeedReceipt(DownloadItem job, I2pSeedRunReceipt receipt, bool local)
    {
        var previous = job.I2pLastSeedRun;
        if (!local) job.I2pLastSeedRun = receipt;
        var entry = new I2pSeedHistoryEntry(receipt.RunId!, job.Id, local ? job.Url : TaskName(job), local, receipt);
        I2pSeedHistoryEntry[] additions = !local && previous is { RunId: null }
            ? [new("previous-" + job.Id, job.Id, entry.Name, false, previous), entry] : [entry];
        bool saved = TrySaveBoundedHistoryBatch(state.I2pSeedHistory, additions, I2pSeedHistoryLimit,
            entries => state.I2pSeedHistory = entries);
        if (!saved) job.I2pLastSeedRun = previous;
        i2pSeedHistoryWriteFailed = !saved;
        return saved;
    }

    private bool SameI2pSeedRoute(I2pSettings settings) =>
        state.I2p.TorrentEnabled && SameI2pTorrentRoute(settings, state.I2p) && settings.PublishDht == state.I2p.PublishDht;

    private void StartI2pTorrentSeed(DownloadItem job)
    {
        if (offlineFixture && i2pSeedFixture is null)
            throw new InvalidOperationException(I18n.Diagnostic("An offline test engine requires a simulated SAM port for I2P seeding.", "1fbd3ee6d864"));
        var settings = state.I2p;
        try { RequireSeedContent(job); }
        catch (Exception error) when (error is IOException or FormatException)
        {
            torrentSeedResults[job.Id] = new(job.TorrentSeedMinutes, job.TorrentUploadLimitKiB, false, error.Message, null, 0);
            return;
        }
        if (torrentSeeds.Count >= 2)
        {
            waitingTorrentSeeds.Add(job.Id);
            torrentSeedResults[job.Id] = new(job.TorrentSeedMinutes, job.TorrentUploadLimitKiB, false,
                "Wait for a free seeding place", null, 0);
            return;
        }

        var cancellation = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        var seed = new SeedRun(cancellation, [], settings);
        torrentSeeds.Add(job.Id, seed);
        torrentIngressResults.Remove(job.Id);
        string path = job.File;
        byte[] raw = TorrentBytes(job)!;
        bool preferV2 = job.TorrentPreferV2 || Torrent.PrefersV2(job.Url);
        int minutes = job.TorrentSeedMinutes;
        int limit = job.TorrentUploadLimitKiB;
        int ratioPercent = job.TorrentSeedRatioPercent;
        var sources = job.TorrentPeerSources;
        torrentSeedResults[job.Id] = new(minutes, limit, true, "I2P source files are checked", null, 0);
        var started = DateTimeOffset.UtcNow;
        string runId = Guid.NewGuid().ToString("N");
        Queue<I2pSeedPublicationStatus> dhtRounds = [];
        DateTimeOffset? listeningSince = null;
        I2pSeedTransportReceipt? transportReceipt = null;
        I2pSeedLocalVerification? localProof = null;
        string? accepted=job.SeedReviewRevision;
        job.SeedReviewRevision=null;
        seed.Work = Task.Run(async () =>
        {
            using var reached = new CancellationTokenSource();
            using var upload = ServiceBudget(scheduledUploadPacer, "i2p", I2pTorrentRoute, job.Id, job);
            upload.Set(limit);
            string end = "I2P seeding ended";
            string outcome = "finished";
            long? target = null;
            bool durationReached = false;
            try
            {
                var source = new Torrent.SeedSource(raw, preferV2);
                using var release=await BeforeSeed(source,path,accepted,cancellation.Token).ConfigureAwait(false);
                target = UploadTargetBytes(source.PayloadLength, ratioPercent);
                durationReached = await source.RunI2p(settings, path, minutes, upload, Incoming,
                    (message, receipts) => Update(view => view with { I2pTrackerStatus = message, I2pTrackers = receipts }),
                    RecordPublication,
                    amount =>
                    {
                        if (Interlocked.Add(ref seed.Uploaded, amount) >= target) reached.Cancel();
                    }, ActiveRoute, cancellation.Token, reached.Token, sources, receipt => transportReceipt = receipt,
                    sample => Update(view => view.I2pPeerExchange is { } prior && prior.Revision > sample.Revision
                        ? view : view with { I2pPeerExchange = sample }), proof => localProof = proof, i2pSeedFixture);
            }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested || reached.IsCancellationRequested) { }
            catch (OperationCanceledException)
            { outcome = "timed-out"; end = "The local I2P session reached the time limit."; }
            catch (Exception error)
            {
                outcome = "failed";
                end = error is IOException or FormatException ? error.Message : "I2P seeding failed.";
            }
            finally
            {
                lock (gate)
                {
                    torrentSeeds.Remove(job.Id);
                    if (!job.Id.StartsWith("local-seed-", StringComparison.Ordinal) && seed.Ingress.Count > 0)
                    {
                        if (torrentIngressResults.Count >= RetainedTorrentJobs)
                            torrentIngressResults.Remove(torrentIngressResults.First().Key);
                        torrentIngressResults[job.Id] = seed.Ingress.Values.Select(entry => entry with { I2pListening = false }).ToArray();
                    }
                    if (outcome == "finished" && cancellation.IsCancellationRequested &&
                        (seed.StopReason == "route-changed" || !SameI2pSeedRoute(settings)))
                    { outcome = "route-changed"; end = "The I2P seeding route has been changed."; }
                    else if (outcome == "finished" && reached.IsCancellationRequested)
                    {
                        outcome = "ratio-reached";
                        end = $"Upload target of {ratioPercent}% reached";
                    }
                    else if (outcome == "finished" && cancellation.IsCancellationRequested)
                    {
                        outcome = seed.StopReason ?? (lifetime.IsCancellationRequested ? "shutdown" : "cancelled");
                        end = "I2P seeding has been terminated.";
                    }
                    else if (outcome == "finished" && durationReached)
                    {
                        outcome = "duration-reached";
                        end = $"Seeding duration of {minutes} minutes reached.";
                    }
                    bool local = job.Id.StartsWith("local-seed-", StringComparison.Ordinal);
                    bool persistedTask = state.Jobs.Any(item => ReferenceEquals(item, job));
                    if (persistedTask || local)
                    {
                        long uploaded = Interlocked.Read(ref seed.Uploaded);
                        var live = SeedStatus(job);
                        var ingress = seed.Ingress.GetValueOrDefault(I2pTorrentRoute);
                        var receipt = new I2pSeedRunReceipt(started, DateTimeOffset.UtcNow, outcome, end, live.I2pDestination,
                            uploaded, ingress?.Handshakes ?? 0, ingress?.LastConfirmedAt, live.I2pDht, live.I2pTrackers ?? [])
                        {
                            RunId = runId, SamPort = settings.SamPort, DhtRounds = [.. dhtRounds],
                            ListeningSince = listeningSince, DurationLimitMinutes = minutes, UploadTargetBytes = target, Transport = transportReceipt,
                            PeerExchange = live.I2pPeerExchange, LocalVerification = localProof
                        };
                        bool saved = SaveI2pSeedReceipt(job, receipt, local);
                        if (persistedTask || localTorrentSeeds.ContainsKey(job.Id))
                            torrentSeedResults[job.Id] = live with
                            {
                                Running = false, Detail = end, Uploaded = uploaded, I2pDestination = null,
                                I2pDht = null, I2pTrackerStatus = null, I2pTrackers = null, I2pPeerExchange = null, I2pLastRun = receipt, I2pLastRunSaved = saved
                            };
                        else torrentSeedResults.Remove(job.Id);
                    }
                    else torrentSeedResults.Remove(job.Id);
                    cancellation.Dispose();
                }
            }
        });

        bool ActiveRoute()
        {
            lock (gate) return !lifetime.IsCancellationRequested && seed.StopReason != "route-changed" && SameI2pSeedRoute(settings);
        }

        void Incoming(string destination, bool listening, bool confirmed)
        {
            lock (gate)
            {
                if (listening) listeningSince ??= DateTimeOffset.UtcNow;
                var prior = seed.Ingress.GetValueOrDefault(I2pTorrentRoute) ??
                    new TorrentIngressStatus(i2pTorrentProfile.Name, null, 0, null, null);
                seed.Ingress[I2pTorrentRoute] = prior with
                {
                    I2pDestination = destination, I2pListening = listening,
                    Handshakes = prior.Handshakes + (confirmed ? 1 : 0),
                    LastConfirmedAt = confirmed ? DateTimeOffset.UtcNow : prior.LastConfirmedAt
                };
                if (listening) Update(view => view with
                {
                    I2pDestination = destination,
                    Detail = confirmed ? "I2P seed · Incoming handshake confirmed" : "I2P-Seed · SAM input ready"
                });
            }
        }

        void RecordPublication(I2pSeedPublicationStatus publication)
        {
            lock (gate)
            {
                if (publication.At is not null)
                {
                    if (dhtRounds.Count == 12) dhtRounds.Dequeue();
                    dhtRounds.Enqueue(publication);
                }
                Update(view => view with { I2pDht = publication });
            }
        }

        void Update(Func<TorrentSeedingView, TorrentSeedingView> change)
        {
            lock (gate)
                if (torrentSeedResults.TryGetValue(job.Id, out var prior)) torrentSeedResults[job.Id] = change(prior);
        }
    }
}
