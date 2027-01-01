using System.Net;
using System.Security.Cryptography;

namespace MultiTunnelDL.Core;

public sealed record FastTrackSettings(bool Enabled, string Supernode = "", string Nickname = "MultiTunnelDL");
public sealed record FastTrackStatus(FastTrackSettings Settings, bool CodecAvailable, bool RouteReady,
    string Detail, FastTrackConnection? LastConnection = null)
{
    public string Code { get; init; } = "disabled";
    public string? RouteId { get; init; }
    public string? Route { get; init; }
    public bool SearchReady { get; init; }
}

public sealed record FastTrackLookupReceipt(string Supernode, string RouteId, string Route, string Hash, long? ExpectedSize,
    string State, int Returned, int Matching, int UsablePeers, string? Detail, DateTimeOffset At)
{
    public string? RunId { get; init; }
    public int? DistinctMatchingPeers { get; init; }
    public int? AlreadyTriedPeers { get; init; }
    public long? ResolvedSize { get; init; }
}

public sealed record FastTrackRunReceipt(string RunId, string Hash, long? Size, string RouteId, string Route,
    DateTimeOffset StartedAt, DateTimeOffset? FinishedAt, string Outcome, DateTimeOffset? RetryAt,
    FastTrackTransferReceipt? Verification, FastTrackPeerAttempt[] Peers, FastTrackLookupReceipt[] Lookups);

public sealed partial class Engine
{
    private CancellationTokenSource? fastTrackOperation;
    private FastTrackConnection? lastFastTrackConnection;
    private string? lastFastTrackFailure;

    public FastTrackSettings GetFastTrackSettings()
    {
        lock (gate) return state.Settings.FastTrack ?? new(false);
    }

    public static FastTrackSettings GetSavedFastTrackSettings() => Storage.Read().Settings.FastTrack ?? new(false);

    public static FastTrackStatus GetSavedFastTrackStatus()
    {
        var settings = GetSavedFastTrackSettings();
        string detail = settings.Enabled ? "The connection status requires a running app instance." :
            "FastTrack is off.";
        return new(settings, FastTrackCodec.Available, false, detail) { Code = settings.Enabled ? "saved-only" : "disabled" };
    }

    public FastTrackStatus GetFastTrackStatus()
    {
        lock (gate)
        {
            var settings = state.Settings.FastTrack ?? new(false);
            bool codec = FastTrackCodec.Available;
            var route = FastTrackVpnCandidate(refreshHost: false);
            var (code, detail) = !settings.Enabled ? ("disabled", "FastTrack is off.") :
                route is null ? ("waiting-route", "FastTrack is waiting for the protected VPN route.") :
                settings.Supernode.Length == 0 ? ("missing-supernode", "Direct FastTrack links are available. Select a supernode for search.") :
                !codec ? ("missing-codec", "Direct FastTrack links are available. The optional codec is missing for search.") :
                fastTrackOperation is not null ? ("search-running", "FastTrack connection is running.") :
                lastFastTrackFailure is { } failure ? ("failed", failure) :
                lastFastTrackConnection is null ? ("ready", "The selected supernode has not yet been contacted in this session.") :
                ("handshake", "The configured Supernode has answered the FastTrack handshake.");
            return new(settings, codec, route is not null, detail, lastFastTrackConnection)
            {
                Code = code,
                RouteId = route?.Id,
                Route = route?.Id == LauncherWindowsVpn ? hostNetwork?.InterfaceName ?? route.Name : route?.Name,
                SearchReady = route is not null && codec && settings.Supernode.Length > 0 && fastTrackOperation is null
            };
        }
    }

    public FastTrackSettings SetFastTrackSettings(bool enabled, string? supernode = null, string? nickname = null)
    {
        lock (gate)
        {
            var previous = state.Settings.FastTrack;
            string endpoint = (supernode ?? previous?.Supernode ?? "").Trim();
            string nick = (nickname ?? previous?.Nickname ?? "MultiTunnelDL").Trim();
            if (!FastTrackWire.NicknameValid(nick))
                throw new FormatException(I18n.Diagnostic("Provide a FastTrack name with up to 32 ASCII letters, numbers, hyphens or underscores.", "b9baef9e55b8"));
            if (endpoint.Length > 0) endpoint = FastTrackSource.Endpoint(endpoint).ToString();
            var settings = new FastTrackSettings(enabled, endpoint, nick);
            if (settings == previous) return settings;
            state.Settings.FastTrack = settings;
            try { Storage.Save(state); }
            catch { state.Settings.FastTrack = previous; throw; }
            InterruptFastTrackWork();
            return settings;
        }
    }

    private void InterruptFastTrackWork()
    {
        lastFastTrackConnection = null;
        lastFastTrackFailure = null;
        fastTrackOperation?.Cancel();
        foreach (var job in state.Jobs.Where(item => item.Kind == "fasttrack"))
            if (running.TryGetValue(job.Id, out var transfer) && !transfer.Cancellation.IsCancellationRequested)
            {
                transfer.Reassign = true;
                transfer.Cancellation.Cancel();
            }
    }

    private Profile? FastTrackVpnCandidate(bool refreshHost = true)
    {
        if (state.Settings.FastTrack is not { Enabled: true }) return null;
        var host = refreshHost ? ReadHostNetwork() : hostNetwork;
        return AppTunnelHostReady(host) ? windowsLauncher : Ed2kVpnCandidate(useHostVpn: false);
    }

    private bool IsFastTrackVpn(Profile? profile) => profile is not null && FastTrackVpnCandidate()?.Id == profile.Id;

    public Task<FastTrackConnection> CheckFastTrack(CancellationToken token) =>
        UseFastTrackSupernode((session, ct) => session.Check(ct), token);

    public Task<FastTrackSearchReport> SearchFastTrack(string query, string? realm, CancellationToken token)
    {
        RequireNetworkAction("fasttrack","search");
        ushort id = (ushort)RandomNumberGenerator.GetInt32(1, 65536);
        byte[] body = FastTrackWire.SearchText(query, id, realm);
        return UseFastTrackSupernode((node, ct) => node.Search(body, id, ct), token);
    }

    public async Task<FastTrackSearchReport> LocateFastTrack(string reference, CancellationToken token)
    {
        RequireNetworkAction("fasttrack","sources");
        var file = FastTrackReference(reference);
        ushort id = (ushort)RandomNumberGenerator.GetInt32(1, 65536);
        byte[] body = FastTrackWire.Locate(file.Hash, id);
        var report = await UseFastTrackSupernode((node, ct) => node.Search(body, id, ct), token);
        return report with
        {
            Files = report.Files.Where(hit => hit.Hash == file.Hash && (file.Size is null || hit.Size == file.Size))
                .Select(hit =>
                {
                    var source = FastTrackSource.Parse(FastTrackDownloadLink(hit)) with { Md5Tree = file.Md5Tree, Name = file.Name ?? hit.Name };
                    return hit with { Name = source.DisplayName, Link = source.Link };
                }).ToArray()
        };
    }

    public async Task<object> QueueFastTrack(string reference, CancellationToken token, string? searchSource = null, string? sha256 = null)
    {
        token.ThrowIfCancellationRequested();
        var file = FastTrackReference(reference);
        var draft = await PrepareDownload(new(file.Link, Kind: "fasttrack"), token);
        draft.Job.SearchSource = searchSource;
        SetFastTrackDraftSha256(draft, sha256);
        return QueuePreparedDownloads([draft], [null], new(StartPaused: true));
    }

    public static void SetFastTrackDraftSha256(DownloadDraft draft, string? value)
    {
        if (draft.Kind != "fasttrack") throw new FormatException(I18n.Diagnostic("The setting applies to a FastTrack file.", "37513678027f"));
        var expected = ExpectedHash.Parse(value);
        if (expected is not (null or { Algorithm: "SHA256" })) throw new FormatException("Enter a SHA-256 checksum with 64 hex characters.");
        draft.Job.ExpectedChecksum = expected?.Stored;
    }

    public static async Task<FastTrackFileVerification> VerifyFastTrackFile(FastTrackVerifyInput request, CancellationToken token)
    {
        var reference = FastTrackReference(request.Reference ?? throw new FormatException(I18n.Diagnostic("Specify a FastTrack identifier or file link.", "26a1aedb59ae")));
        var expected = ExpectedHash.Parse(request.Sha256);
        if (expected is not (null or { Algorithm: "SHA256" })) throw new FormatException("Enter a SHA-256 checksum with 64 hex characters.");
        var path = request.Path ?? throw new FormatException(I18n.Diagnostic("Select a local file for verification.", "48c99a1d8e39"));
        await using var file = LocalShareFiles.Open(path, randomAccess: true);
        return await FastTrackDownload.Verify(file, Path.GetFileName(path), reference, expected?.Digest, token);
    }

    private static FastTrackSource FastTrackReference(string reference)
    {
        string value = reference.Trim();
        return value.Length is 40 or 72 && value.All(Uri.IsHexDigit)
            ? FastTrackSource.ForIdentity(value, null, null) : FastTrackSource.Parse(value);
    }

    public static string FastTrackDownloadLink(FastTrackPeerFile file) => file.Link ?? FastTrackSource.ForHit(file).Link;

    public static string FastTrackDownloadLink(string identity, long? size, string? name) =>
        FastTrackSource.ForIdentity(identity, size, name).Link;

    private async Task<SearchResults> SearchFastTrackSources(string query, CancellationToken token)
    {
        var report = await SearchFastTrack(query, null, token);
        var result = new SearchResults(report.Files.Select(DescribeFastTrackHit).ToArray(), report.Completed || report.Limited ? [] : [report.Detail]);
        return report.Connection.RouteId is { } route && IPEndPoint.TryParse(report.Connection.Endpoint, out var endpoint)
            ? result with { Connection = new("fasttrack-supernode", route, endpoint.Address.ToString()) }
            : result;
    }

    public static SearchHit DescribeFastTrackHit(FastTrackPeerFile file)
    {
        var media = SearchMedia.FromRelease(file.Name, key => key switch
        {
            "language" => file.Language ?? "",
            "resolution" when file.Height is int height => FormattableString.Invariant($"{height}p"),
            "year" when file.Year is int year => FormattableString.Invariant($"{year}"),
            "bitratekbps" when file.BitrateKbps is int bitrate => FormattableString.Invariant($"{bitrate}"),
            _ => ""
        });
        string? category = file.ContentCategory ?? (media.Season is not null && media.Extension is
            (".avi" or ".mkv" or ".mov" or ".mp4" or ".m4v" or ".webm" or ".wmv") ? ContentCategories.Television : null);
        return new(file.Name, "FastTrack · KaZaA", "fasttrack", FastTrackDownloadLink(file), file.Size,
            InfoHash: file.Hash, ContentCategory: category) { DirectIntake = true, Media = media };
    }

    internal static string MergeFastTrackLinks(string link, IEnumerable<SearchHit> alternatives)
    {
        var source = FastTrackSource.Parse(link);
        var peers = source.Peers.Concat(alternatives.Where(item => item.Kind == "fasttrack")
            .Select(item => FastTrackSource.Parse(item.Link)).Where(other => other.Key == source.Key)
            .SelectMany(other => other.Peers));
        return source.WithPeers(peers).Link;
    }

    private async Task<T> UseFastTrackSupernode<T>(Func<FastTrackSupernode, CancellationToken, Task<T>> task, CancellationToken token)
    {
        using var operation = CancellationTokenSource.CreateLinkedTokenSource(token, lifetime.Token);
        operation.CancelAfter(TimeSpan.FromSeconds(45));
        FastTrackSettings settings;
        lock (gate)
        {
            settings = state.Settings.FastTrack ?? new(false);
            if (!settings.Enabled || settings.Supernode.Length == 0)
                throw new IOException(I18n.Diagnostic("Activate FastTrack and save the known supernode.", "d3a8ea20c286"));
            if (!FastTrackCodec.Available) throw new IOException(I18n.Diagnostic("The optional FastTrack codec is missing in the start folder.", "db49d8c6a021"));
            if (fastTrackOperation is not null) throw new IOException(I18n.Diagnostic("There is already a FastTrack search or connection control.", "17c36d5345e6"));
            fastTrackOperation = operation;
            lastFastTrackFailure = null;
        }
        try
        {
            return await UseProtectedLegacyTransport((route, choice) => ContactFastTrack(route, choice, settings, async (session, ct) =>
            {
                var result = await task(session, ct);
                lock (gate)
                {
                    ct.ThrowIfCancellationRequested();
                    lastFastTrackConnection = session.Report();
                }
                return result;
            }, operation.Token), operation.Token);
        }
        catch (Exception error) when (!token.IsCancellationRequested && !lifetime.IsCancellationRequested &&
            error is IOException or OperationCanceledException or System.Net.Sockets.SocketException)
        {
            lock (gate)
                if (state.Settings.FastTrack == settings)
                {
                    lastFastTrackConnection = null;
                    lastFastTrackFailure = error is OperationCanceledException ? "Time limit for the FastTrack connection." : error.Message;
                }
            if (error is OperationCanceledException && !operation.IsCancellationRequested)
                throw new IOException(I18n.Diagnostic("Time limit for registration on the FastTrack supernode.", "3142081ff475"), error);
            throw;
        }
        finally { lock (gate) fastTrackOperation = null; }
    }

    private static async Task<T> ContactFastTrack<T>(Transport route, RouteServiceChoice choice, FastTrackSettings settings,
        Func<FastTrackSupernode, CancellationToken, Task<T>> task, CancellationToken token)
    {
        if (!route.LauncherTransportAvailable) throw new IOException(I18n.Diagnostic("Protected FastTrack transport is not available.", "6c9d58abb70f"));
        using var setup = CancellationTokenSource.CreateLinkedTokenSource(token);
        setup.CancelAfter(TimeSpan.FromSeconds(14));
        var endpoint = FastTrackSource.Endpoint(settings.Supernode);
        await using var codec = await FastTrackCodec.Start(setup.Token);
        await using var peer = await route.OpenPeer(endpoint, setup.Token);
        var session = await FastTrackSupernode.Connect(peer, codec, endpoint, settings.Nickname,
            route.WindowsVpnAdapterId is null ? "App-VPN" : "Windows-VPN", setup.Token);
        session.RecordRoute(choice);
        return await task(session, token);
    }

    private async Task<string> DownloadFastTrack(Transport route, DownloadItem job, Transfer transfer, string staging,
        Action<long, long?> progress, Action<string?> remember, CancellationToken token)
    {
        var source = FastTrackSource.Parse(job.Url);
        string runId = transfer.TransportRunId;
        FastTrackSettings settings;
        RouteServiceChoice choice;
        FastTrackRunReceipt run;
        lock (gate)
        {
            settings = state.Settings.FastTrack ?? new(false);
            var routeName = transfer.ProfileId == LauncherWindowsVpn ? hostNetwork?.InterfaceName ?? windowsLauncher.Name :
                TorrentRouteName(transfer.ProfileId);
            choice = new(transfer.ProfileId, routeName);
            job.FastTrackTransfer = null;
            run = new(runId, source.Hash, source.Size, choice.Id, choice.Name, transfer.StartedAt, null, "running", null, null, [], []);
            job.FastTrackRuns = [.. (job.FastTrackRuns ?? []).TakeLast(4), run];
        }
        string? reportingNode = null;
        string outcome = "failed";
        DateTimeOffset? wake = null;
        try
        {
            if (source.Peers.Length == 0) source = await FindSources(source, []);
            FastTrackTransferReceipt evidence;
            try { evidence = await Save(source); }
            catch (FastTrackPeersUnavailable initial) when (reportingNode is null && settings.Supernode.Length != 0 && FastTrackCodec.Available)
            {
                try { source = await FindSources(source, source.Peers); }
                catch (IOException) when (initial.RetryAt is not null && !token.IsCancellationRequested)
                { throw new FastTrackPeersUnavailable(initial.Message, initial.RetryAt); }
                try { evidence = await Save(source); }
                catch (FastTrackPeersUnavailable alternate) when (initial.RetryAt is { } retry &&
                    (alternate.RetryAt is null || retry < alternate.RetryAt))
                { throw new FastTrackPeersUnavailable(alternate.Message, retry); }
            }
            lock (gate)
            {
                job.FastTrackTransfer = evidence with { Route = choice.Name, Supernode = reportingNode };
                TaskEvent(job, "fasttrack-identifier-checked");
            }
            outcome = "verified";
            return source.DisplayName;
        }
        catch (FastTrackPeersUnavailable error) when (error.RetryAt is { } retry)
        { wake = retry; outcome = "peer-wait"; throw; }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        { outcome = "cancelled"; throw; }
        finally
        {
            lock (gate)
            {
                var finished = BuildFastTrackRun(job, run) with
                { Outcome = outcome, FinishedAt = DateTimeOffset.UtcNow, RetryAt = wake, Size = source.Size };
                job.FastTrackRuns = (job.FastTrackRuns ?? []).Select(item => item.RunId == runId ? finished : item).ToArray();
            }
        }

        Task<FastTrackTransferReceipt> Save(FastTrackSource file) => FastTrackDownload.Save(route.OpenPeer, file, settings.Nickname,
            staging, job.ResumeTag, remember, progress, transfer.Pacer, attempt =>
            {
                lock (gate)
                {
                    var entry = attempt with { Route = choice.Name, Supernode = reportingNode, RunId = runId };
                    var previousAttempts = job.FastTrackAttempts;
                    var previousWaits = job.FastTrackPeerWaits;
                    var knownWaits = CurrentFastTrackWaits(job).ToArray();
                    job.FastTrackAttempts = [.. (previousAttempts ?? []).TakeLast(15), entry];
                    if (entry is { Code: "peer-busy", RetryAt: { } retryAt } &&
                        !knownWaits.Any(wait => wait.Peer == entry.Peer && wait.RetryAt >= retryAt))
                        job.FastTrackPeerWaits = knownWaits.Where(wait => wait.Peer != entry.Peer)
                            .Append(FastTrackPeerWait.FromAttempt(entry, retryAt))
                            .OrderByDescending(wait => wait.RetryAt).Take(32).ToArray();
                    else if (previousWaits is null && knownWaits.Length != 0)
                        job.FastTrackPeerWaits = knownWaits;
                    if (ReferenceEquals(previousWaits, job.FastTrackPeerWaits)) return;
                    try { Storage.Save(state); }
                    catch
                    {
                        job.FastTrackPeerWaits = previousWaits;
                        job.FastTrackAttempts = previousAttempts;
                        throw;
                    }
                }
            }, token, RetryPeerAt, ExpectedHash.Parse(job.ExpectedChecksum) is { Algorithm: "SHA256" } expected ? expected.Digest : null);

        DateTimeOffset? RetryPeerAt(string peer)
        {
            lock (gate) return CurrentFastTrackWaits(job).FirstOrDefault(wait => wait.Peer == peer)?.RetryAt;
        }

        async Task<FastTrackSource> FindSources(FastTrackSource file, IPEndPoint[] alreadyTried)
        {
            RequireNetworkAction("fasttrack","sources");
            ushort id = (ushort)RandomNumberGenerator.GetInt32(1, 65536);
            byte[] query = FastTrackWire.Locate(file.Hash, id);
            var receipt = new FastTrackLookupReceipt(settings.Supernode, choice.Id, choice.Name, file.Hash, file.Size,
                "locating", 0, 0, 0, null, DateTimeOffset.UtcNow) { RunId = runId };
            try
            {
                var report = await ContactFastTrack(route, choice, settings, (node, ct) => node.Search(query, id, ct), token);
                reportingNode = report.Connection.Endpoint;
                receipt = receipt with
                {
                    Returned = report.Files.Length,
                    Matching = report.Files.Count(hit => hit.Hash == file.Hash && (file.Size is null || hit.Size == file.Size)),
                    State = report.Completed || report.Limited ? "resolved" : "partial", Detail = report.Detail
                };
                var (resolved, matched, excluded) = ResolveFastTrackFile(file, report, alreadyTried);
                receipt = receipt with { DistinctMatchingPeers = matched, AlreadyTriedPeers = excluded, ResolvedSize = resolved.Size,
                    UsablePeers = resolved.Peers.Length };
                if (resolved.Peers.Length == 0)
                    throw new IOException(I18n.Diagnostic("The configured FastTrack supernode did not report another TCP source.", "d8feb3dd32e3"));
                return resolved;
            }
            catch (Exception error)
            {
                receipt = receipt with
                {
                    State = token.IsCancellationRequested ? "cancelled" : "failed",
                    Detail = error is IOException ? error.Message : Outcome(error)
                };
                throw;
            }
            finally
            {
                lock (gate) job.FastTrackLookups = [.. (job.FastTrackLookups ?? []).TakeLast(7), receipt];
            }
        }
    }

    public FastTrackRunReceipt FastTrackRun(string id, string runId)
    {
        lock (gate) return ReadFastTrackRun(state, id, runId, running.GetValueOrDefault(id)?.TransportRunId);
    }

    internal static FastTrackRunReceipt SavedFastTrackRun(string id, string runId) => ReadFastTrackRun(Storage.Read(), id, runId, null);

    private static FastTrackRunReceipt ReadFastTrackRun(State state, string id, string runId, string? activeId)
    {
        if (!Guid.TryParseExact(runId, "N", out var key)) throw new FormatException(I18n.Diagnostic("Enter the identifier of the FastTrack transfer.", "3cad800ce86a"));
        var job = state.Jobs.Find(job => job.Id == id && job.Kind == "fasttrack")
            ?? throw new FileNotFoundException(I18n.Diagnostic("The FastTrack job is not stored.", "f0dfc3953a3c"));
        var run = job.FastTrackRuns?.LastOrDefault(item => item.RunId == key.ToString("N"))
            ?? throw new FileNotFoundException(I18n.Diagnostic("The FastTrack run is not stored for this order.", "286bb05e05e4"));
        return run.FinishedAt is not null ? run with { Peers = [.. run.Peers], Lookups = [.. run.Lookups] } :
            BuildFastTrackRun(job, run) with { Outcome = activeId == run.RunId ? run.Outcome : "interrupted" };
    }

    private static FastTrackRunReceipt BuildFastTrackRun(DownloadItem job, FastTrackRunReceipt run) => run with
    {
        Peers = (job.FastTrackAttempts ?? []).Where(item => item.RunId == run.RunId).ToArray(),
        Lookups = (job.FastTrackLookups ?? []).Where(item => item.RunId == run.RunId).ToArray(),
        Verification = job.FastTrackRuns?.LastOrDefault()?.RunId == run.RunId ? job.FastTrackTransfer : null
    };

    internal static (FastTrackSource Source, int Matched, int Excluded) ResolveFastTrackFile(
        FastTrackSource source, FastTrackSearchReport report, IPEndPoint[] alreadyTried)
    {
        var matches = report.Files.Where(file => file.Hash == source.Hash && file.Endpoint is not null &&
            (source.Size is null || file.Size == source.Size)).ToArray();
        if (matches.Length == 0)
            throw new IOException(report.Completed || report.Limited
                ? "The supernode has not reported a directly accessible TCP source for this FastTrack identifier."
                : report.Detail);
        if (source.Size is null && matches.Select(file => file.Size).Distinct().Take(2).Count() != 1)
            throw new IOException(I18n.Diagnostic("Several sizes have been reported for the FastTrack identifier. Select a hit with known size.", "5c2e2e387c47"));
        var peers = matches.Select(file => FastTrackSource.Endpoint(file.Endpoint!)).Distinct().ToArray();
        var fresh = peers.Except(alreadyTried).ToArray();
        return ((source with { Size = matches[0].Size, Name = source.Name ?? matches[0].Name }).WithPeers(fresh),
            peers.Length, peers.Length - fresh.Length);
    }
}
