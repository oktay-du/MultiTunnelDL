using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.Json;

namespace MultiTunnelDL.Core;

public sealed record WinMxWpnSettings(bool Enabled, string Primary = "", string Nickname = "MultiTunnelDL");

public sealed record WinMxWpnActivity(string Id, string Kind, string Phase, string Primary, DateTimeOffset StartedAt)
{
    public DateTimeOffset? FinishedAt { get; init; }
    public string? RouteId { get; init; }
    public string? Route { get; init; }
    public string? Peer { get; init; }
    public long Bytes { get; init; }
    public long? Total { get; init; }
    public string? Detail { get; init; }
    public WinMxWpnDownload? Download { get; init; }
    public string? FileName { get; init; }
    public int? ResultCount { get; init; }
    public string? FailedDuring { get; init; }
    public string? FailureCode { get; init; }
    public WinMxWpnVerification? Verification { get; init; }
    public WinMxWpnSourceAttempt[] Sources { get; init; } = [];
    public string? ReviewRevision { get; init; }
    public SearchRunOrigin? SearchOrigin { get; init; }
}

public sealed record WinMxWpnStatus(bool Enabled, string Primary, string Nickname, bool Live, WinMxWpnActivity? Activity)
{
    public WinMxWpnActivity[] Recent { get; init; } = [];
    public bool HistoryWriteFailed { get; init; }
}

public sealed partial class Engine
{
    private const int WinMxHistoryLimit = 32;
    private CancellationTokenSource? winMxWpnOperation;
    private bool winMxWpnHistoryWriteFailed;
    private WinMxWpnActivity? winMxWpnActivity;

    public WinMxWpnStatus GetWinMxWpnStatus()
    {
        lock (gate) return DescribeWinMxWpnStatus(state, live: true, winMxWpnActivity, winMxWpnHistoryWriteFailed);
    }

    public static WinMxWpnStatus GetSavedWinMxWpnStatus() => DescribeWinMxWpnStatus(Storage.Read(), live: false, null, false);

    private static WinMxWpnStatus DescribeWinMxWpnStatus(State state, bool live, WinMxWpnActivity? activity, bool historyWriteFailed)
    {
        var settings = state.Settings.WinMxWpn ?? new(false);
        return new(settings.Enabled, settings.Primary, settings.Nickname, live, activity is null ? null : CopyWinMxActivity(activity))
        {
            Recent = state.WinMxWpnHistory.AsEnumerable().Reverse().Select(CopyWinMxActivity).ToArray(),
            HistoryWriteFailed = historyWriteFailed
        };
    }

    public WinMxWpnActivity WinMxWpnOperation(string id)
    {
        lock (gate) return FindWinMxWpnOperation(state.WinMxWpnHistory, winMxWpnActivity, id);
    }

    internal static WinMxWpnActivity SavedWinMxWpnOperation(string id) => FindWinMxWpnOperation(Storage.Read().WinMxWpnHistory, null, id);

    private static WinMxWpnActivity FindWinMxWpnOperation(List<WinMxWpnActivity> history, WinMxWpnActivity? active, string id)
    {
        if (!Guid.TryParseExact(id, "N", out var key)) throw new FormatException(I18n.Diagnostic("Provide a valid WPN process identifier.", "3983afd37780"));
        string normalized = key.ToString("N");
        var entry = active?.Id == normalized ? active : history.FindLast(item => item.Id == normalized);
        return entry is null ? throw new FileNotFoundException(I18n.Diagnostic("The WPN process was not found.", "5ae1aa103e3e")) : CopyWinMxActivity(entry);
    }

    private static WinMxWpnActivity CopyWinMxActivity(WinMxWpnActivity item) => item with
    {
        Sources = [.. item.Sources],
        Download = item.Download is { } download ? download with { Sources = [.. download.Sources] } : null
    };

    public WinMxWpnStatus StopWinMxWpnOperation(string id)
    {
        lock (gate)
        {
            if (winMxWpnActivity is not { } active || active.Id != id)
                throw new FormatException(I18n.Diagnostic("The WPN process is unknown.", "f448033c0127"));
            if (active.FinishedAt is null && winMxWpnOperation is { IsCancellationRequested: false } operation)
            {
                winMxWpnActivity = active with { Phase = "cancelling" };
                operation.Cancel();
            }
            return GetWinMxWpnStatus();
        }
    }

    public WinMxWpnSettings GetWinMxWpnSettings()
    {
        lock (gate) return state.Settings.WinMxWpn ?? new(false);
    }

    public static WinMxWpnSettings GetSavedWinMxWpnSettings() => Storage.Read().Settings.WinMxWpn ?? new(false);

    public WinMxWpnSettings SetWinMxWpnSettings(bool enabled, string? primary = null, string? nickname = null)
    {
        lock (gate)
        {
            var previous = state.Settings.WinMxWpn;
            primary = (primary ?? previous?.Primary ?? "").Trim();
            nickname = (nickname ?? previous?.Nickname ?? "MultiTunnelDL").Trim();
            if (!WinMxWpnClient.ValidNickname(nickname))
                throw new FormatException(I18n.Diagnostic("For WPN, select a name with up to 32 ASCII characters.", "ece3b287be7e"));
            if (enabled || primary.Length > 0) primary = ParseWinMxPrimary(primary).ToString();
            var updated = new WinMxWpnSettings(enabled, primary, nickname);
            if (updated == previous) return updated;
            state.Settings.WinMxWpn = updated;
            try { Storage.Save(state); }
            catch { state.Settings.WinMxWpn = previous; throw; }
            CancelWinMxWpnWork();
            return updated;
        }
    }

    private static IPEndPoint ParseWinMxPrimary(string endpoint) =>
        IPEndPoint.TryParse(endpoint, out var parsed) && Gnutella.PublicPeer(parsed.Address, parsed.Port) ? parsed :
            throw new FormatException(I18n.Diagnostic("Enter a known WPN primary as a public IPv4 address with TCP port.", "7227b7e0fd33"));

    public Task<WinMxWpnPeer> CheckWinMxWpn(CancellationToken token) =>
        UseWinMxWpn("check", (session, _, _, _) => Task.FromResult(session.Peer), token);

    public Task<WinMxWpnHit[]> SearchWinMxWpn(string term, CancellationToken token)
    {
        RequireNetworkAction("winmx","search");
        byte[] query = WinMxWpnClient.SearchBody(term);
        return UseWinMxWpn("search", (session, _, _, ct) => session.Search(query, ct), token);
    }

    public Task<WinMxWpnRoom[]> WinMxWpnRooms(CancellationToken token) =>
        UseWinMxWpn("rooms", (session, _, _, ct) => session.Rooms(ct), token);

    public async Task<WinMxWpnSearchGroup[]> SearchWinMxWpnGroups(string term, CancellationToken token) =>
        GroupWinMxWpnHits(await SearchWinMxWpn(term, token));

    public static WinMxWpnSearchGroup[] GroupWinMxWpnHits(IEnumerable<WinMxWpnHit> hits) =>
        hits.GroupBy(hit => hit.GroupKey, StringComparer.Ordinal).Select(group =>
        {
            var files = group.ToArray();
            var first = files[0];
            var id = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(group.Key)));
            return new WinMxWpnSearchGroup(id, first.Name, first.Size, first.GroupableHash, files);
        }).ToArray();

    public static Task<WinMxWpnFileCheck> VerifyWinMxWpnFile(WinMxWpnVerifyInput input, CancellationToken token) =>
        WinMxWpnTransfer.VerifyLocal(input, token);

    private sealed record ReviewedWpnDownload(WinMxWpnDownloadPreview Preview, WinMxWpnHit[] Candidates);

    public WinMxWpnDownloadPreview PreviewWinMxWpnDownload(WinMxWpnDownloadInput input) =>
        ReviewWinMxWpnDownload(input, GetWinMxWpnSettings()).Preview;

    internal static WinMxWpnDownloadPreview PreviewSavedWinMxWpnDownload(WinMxWpnDownloadInput input) =>
        PreviewWinMxWpnDownload(input, GetSavedWinMxWpnSettings());

    internal static WinMxWpnDownloadPreview PreviewWinMxWpnDownload(WinMxWpnDownloadInput input, WinMxWpnSettings settings) =>
        ReviewWinMxWpnDownload(input, settings).Preview;

    private static ReviewedWpnDownload ReviewWinMxWpnDownload(WinMxWpnDownloadInput input, WinMxWpnSettings settings)
    {
        if (!settings.Enabled) throw new IOException(I18n.Diagnostic("Activate WPN and save a known primary.", "15d5bc26f272"));
        var hit = input.Hit ?? throw new FormatException(I18n.Diagnostic("Specify a WPN search hit.", "460e9656bb01"));
        var candidates = WinMxWpnTransfer.ReviewSources(hit, input.Alternates, input.Sha256);
        var primary = ParseWinMxPrimary(settings.Primary).ToString();
        if (!primary.Equals(hit.Primary, StringComparison.OrdinalIgnoreCase))
            throw new WinMxWpnTransferException("stale_primary", I18n.Diagnostic("Find the WPN hit again at the currently selected primary.", "cfa3d7f25514"));
        var destination = input.Destination ?? throw new FormatException(I18n.Diagnostic("Specify a local destination file.", "4fef039ebab5"));
        if (!Path.IsPathFullyQualified(destination) ||
            !ArchiveExtraction.IsSafeFileName(Path.GetFileName(destination)))
            throw new FormatException(I18n.Diagnostic("Select a new output file in an existing folder.", "b5491f580df8"));
        destination = Path.GetFullPath(destination);
        if (Path.GetDirectoryName(destination) is not string folder)
            throw new FormatException(I18n.Diagnostic("Select a new output file in an existing folder.", "b5491f580df8"));
        _ = LocalShareFiles.ValidatePath(folder);
        if (!Directory.Exists(folder))
            throw new FormatException(I18n.Diagnostic("Select a new output file in an existing folder.", "b5491f580df8"));
        if (Path.Exists(destination)) throw new WinMxWpnTransferException("destination_conflict", "The chosen objective has already been proven.");
        var mxHash = hit.Hash.ToLowerInvariant();
        var sha256 = input.Sha256?.ToLowerInvariant();
        var sources = candidates.Select(source => new WinMxWpnDownloadSource(source.Nickname, source.UserId, source.RemotePath, source.Queue)).ToArray();
        var material = JsonSerializer.SerializeToUtf8Bytes(new
        {
            destination, primary, settings.Nickname, hit.Name, hit.Size, mxHash, sha256,
            sources = sources.Select(source => new { source.Nickname, source.UserId, source.RemotePath })
        }, Storage.Json);
        var revision = Convert.ToHexStringLower(SHA256.HashData(material));
        return new(new(destination, hit.Name, hit.Size, primary, mxHash, sha256, sources,
            sha256 is not null && sources.Length > 1, revision), candidates);
    }

    public Task<WinMxWpnDownload> DownloadWinMxWpn(WinMxWpnHit hit, string destination, string? expectedSha256,
        CancellationToken token, WinMxWpnHit[]? alternates = null) =>
        DownloadWinMxWpn(new(hit, destination, expectedSha256, alternates), token);

    public Task<WinMxWpnDownload> DownloadWinMxWpn(WinMxWpnDownloadInput input, CancellationToken token) =>
        DownloadWinMxWpnCore(input, token, null);

    private Task<WinMxWpnDownload> DownloadWinMxWpnCore(WinMxWpnDownloadInput input, CancellationToken token, SearchRunOrigin? searchOrigin)
    {
        RequireNetworkAction("winmx","fetch");
        if (input.ExpectedRevision is { } revision && (revision.Length != 64 || !revision.All(char.IsAsciiHexDigit)))
            throw new FormatException(I18n.Diagnostic("The WPN preview identifier shall contain 64 hex characters.", "8f9ee3bf289a"));
        var reviewedSettings = GetWinMxWpnSettings();
        var (preview, candidates) = ReviewWinMxWpnDownload(input, reviewedSettings);
        if (input.ExpectedRevision is { } expected && !preview.Revision.Equals(expected, StringComparison.OrdinalIgnoreCase))
            throw new WinMxWpnTransferException("wpn_review_changed", I18n.Diagnostic("WPN target, file check, setting or source selection have changed.", "c214adf2b694"));
        string destination = preview.Destination;
        string? expectedSha256 = preview.ExpectedSha256;
        return RunWinMxWpn("download", async (settings, primary, route, choice, ct) =>
        {
            var receipts = new List<WinMxWpnSourceAttempt>(candidates.Length);
            await using var staging = expectedSha256 is not null && candidates.Length > 1 ? new WinMxWpnTransfer.Staging(destination) : null;
            for (int index = 0; index < candidates.Length; index++)
            {
                var candidate = candidates[index];
                var started = DateTimeOffset.UtcNow;
                string phase = "connecting-primary";
                string? peer = null, code = null;
                string outcome = "interrupted";
                long bytes = 0;
                long reused = staging?.Length ?? 0;
                bool transferBegan = false, retryClean = false;
                WinMxWpnDownload? saved = null;
                UpdateWinMxActivity(activity => activity with { Bytes = reused, Peer = null, Phase = phase });
                try
                {
                    saved = await WithWinMxWpnSession(settings, primary, route, choice, async session =>
                    {
                        using var setup = CancellationTokenSource.CreateLinkedTokenSource(ct);
                        setup.CancelAfter(TimeSpan.FromSeconds(25));
                        UpdatePhase("locating-peer");
                        var endpoint = await session.GetFilePeer(candidate, setup.Token);
                        peer = endpoint.ToString();
                        UpdateWinMxActivity(activity => activity with { Peer = peer });
                        UpdatePhase("connecting-peer");
                        await using var source = await route.OpenPeer(endpoint, setup.Token);
                        using var pacer = ServiceBudget(downloadPacer, "winmx", choice.Id, preview.Revision);
                        long sample = Stopwatch.GetTimestamp();
                        return await WinMxWpnTransfer.Save(source, candidate, session.Peer.Nickname, destination, expectedSha256, pacer, ct, count =>
                        {
                            bytes = Math.Max(0, count - reused);
                            if (count != candidate.Size && Stopwatch.GetElapsedTime(sample) < TimeSpan.FromMilliseconds(200)) return;
                            sample = Stopwatch.GetTimestamp();
                            UpdateWinMxActivity(activity => activity with { Bytes = count });
                        }, UpdatePhase, staging);
                    }, ct);
                    outcome = "verified";
                }
                catch (Exception error)
                {
                    outcome = ct.IsCancellationRequested ? "interrupted" : "failed";
                    code = error switch
                    {
                        WinMxWpnTransferException transfer => transfer.Code,
                        OperationCanceledException => ct.IsCancellationRequested ? "interrupted" : "peer_timeout",
                        SocketException or HttpRequestException => "connection_failed",
                        IOException => "io_failed", _ => "transfer_failed"
                    };
                    retryClean = !ct.IsCancellationRequested && reused > 0 && error is WinMxWpnTransferException
                        { Code: "sha256_mismatch" or "mxhash_mismatch" };
                    if (!retryClean && (index == candidates.Length - 1 || ct.IsCancellationRequested || !CanTryAnotherWinMxSource(error, phase))) throw;
                }
                finally
                {
                    receipts.Add(new(candidate.Nickname, peer, bytes, outcome, phase, code, started, DateTimeOffset.UtcNow)
                    { ReusedBytes = transferBegan ? reused : 0 });
                    lock (gate)
                        if (winMxWpnActivity is { FinishedAt: null } activity)
                            winMxWpnActivity = activity with { Sources = [.. receipts] };
                }
                if (saved is not null) return saved with
                { RouteId = choice.Id, Peer = peer, Sources = [.. receipts], ReviewRevision = preview.Revision };
                if (retryClean) index--;

                void UpdatePhase(string value)
                {
                    phase = value;
                    if (value == "downloading") transferBegan = true;
                    UpdateWinMxActivity(activity => activity with { Phase = value });
                }
            }
            throw new IOException(I18n.Diagnostic("No selected WPN source could transfer the file.", "31408533268b"));
        }, token, TimeSpan.FromHours(2), fileName: Path.GetFileName(destination), total: preview.Bytes,
            reviewedSettings: reviewedSettings, reviewRevision: preview.Revision, searchOrigin: searchOrigin);
    }

    private static bool CanTryAnotherWinMxSource(Exception error, string phase) => error switch
    {
        WinMxWpnTransferException failure => failure.Code is not ("destination_conflict" or "destination_unavailable" or "stale_primary"),
        OperationCanceledException => phase is "locating-peer" or "connecting-peer" or "negotiating-transfer" or "downloading",
        IOException or SocketException or HttpRequestException => phase is "locating-peer" or "connecting-peer",
        _ => false
    };

    private Task<T> UseWinMxWpn<T>(string kind,
        Func<WinMxWpnClient, Transport, RouteServiceChoice, CancellationToken, Task<T>> action, CancellationToken token) =>
        RunWinMxWpn(kind, (settings, primary, route, choice, ct) => WithWinMxWpnSession(settings, primary, route, choice,
            session => action(session, route, choice, ct), ct), token);

    private async Task<T> WithWinMxWpnSession<T>(WinMxWpnSettings settings, IPEndPoint primary, Transport route, RouteServiceChoice choice,
        Func<WinMxWpnClient, Task<T>> action, CancellationToken token)
    {
        using var setup = CancellationTokenSource.CreateLinkedTokenSource(token);
        setup.CancelAfter(TimeSpan.FromSeconds(12));
        UpdateWinMxActivity(activity => activity with { Phase = "connecting-primary", RouteId = choice.Id, Route = choice.Name });
        await using var connection = await route.OpenPeer(primary, setup.Token);
        var session = await WinMxWpnClient.Connect(connection, primary, settings.Nickname, setup.Token);
        UpdateWinMxActivity(activity => activity with { Phase = "connected" });
        return await action(session);
    }

    private async Task<T> RunWinMxWpn<T>(string kind,
        Func<WinMxWpnSettings, IPEndPoint, Transport, RouteServiceChoice, CancellationToken, Task<T>> action, CancellationToken token,
        TimeSpan? timeout = null, string? fileName = null, long? total = null,
        WinMxWpnSettings? reviewedSettings = null, string? reviewRevision = null, SearchRunOrigin? searchOrigin = null)
    {
        using var operation = CancellationTokenSource.CreateLinkedTokenSource(token, lifetime.Token);
        operation.CancelAfter(timeout ?? TimeSpan.FromSeconds(45));
        WinMxWpnSettings settings;
        IPEndPoint primary;
        lock (gate)
        {
            settings = state.Settings.WinMxWpn ?? new(false);
            if (!settings.Enabled) throw new IOException(I18n.Diagnostic("Activate WPN and save a known primary.", "15d5bc26f272"));
            primary = ParseWinMxPrimary(settings.Primary);
            if (reviewedSettings is not null && settings != reviewedSettings)
                throw new WinMxWpnTransferException("wpn_review_changed", I18n.Diagnostic("WPN settings have changed since the preview.", "6c7abbcac6f3"));
            if (winMxWpnOperation is not null) throw new IOException(I18n.Diagnostic("A WPN process is already underway.", "ea1ef2d258ee"));
            winMxWpnOperation = operation;
            winMxWpnActivity = new(Guid.NewGuid().ToString("N"), kind, "waiting-route", primary.ToString(), DateTimeOffset.UtcNow)
            { FileName = fileName, Total = total, ReviewRevision = reviewRevision, SearchOrigin = searchOrigin };
        }
        try
        {
            using var domainFilter = UseDomainFilter(DomainFilterUse.Torrent);
            var result = await UseProtectedLegacyTransport((route, choice) =>
                action(settings, primary, route, choice, operation.Token), operation.Token);
            Finish("finished", null, result is WinMxWpnDownload download ? download : null, result switch
            {
                WinMxWpnHit[] hits => hits.Length, WinMxWpnRoom[] rooms => rooms.Length, _ => null
            });
            return result;
        }
        catch (OperationCanceledException)
        {
            bool cancelled;
            lock (gate) cancelled = winMxWpnActivity?.Phase == "cancelling" || token.IsCancellationRequested || lifetime.IsCancellationRequested;
            Finish(cancelled ? "cancelled" : "timed-out", null, null);
            throw;
        }
        catch (Exception error)
        {
            Finish("failed", error is IOException or FormatException ? error.Message : Outcome(error), null,
                failure: error as WinMxWpnTransferException);
            throw;
        }
        finally { lock (gate) winMxWpnOperation = null; }

        void Finish(string phase, string? detail, WinMxWpnDownload? download, int? count = null,
            WinMxWpnTransferException? failure = null)
        {
            lock (gate)
            {
                if (winMxWpnActivity is not { } current) return;
                var finished = winMxWpnActivity = current with
                {
                    Phase = phase, Detail = detail, Download = download is null ? null : download with { Sources = [.. download.Sources] },
                    Bytes = download?.Bytes ?? current.Bytes,
                    FinishedAt = DateTimeOffset.UtcNow, ResultCount = count,
                    FailedDuring = phase is "failed" or "timed-out" ? current.Phase : null,
                    FailureCode = failure?.Code, Verification = failure?.Verification ?? download?.Verification
                };
                winMxWpnHistoryWriteFailed = !TrySaveBoundedHistory(state.WinMxWpnHistory, finished, WinMxHistoryLimit,
                    entries => state.WinMxWpnHistory = entries);
            }
        }
    }

    private void UpdateWinMxActivity(Func<WinMxWpnActivity, WinMxWpnActivity> change)
    {
        lock (gate)
            if (winMxWpnOperation is { IsCancellationRequested: false } && winMxWpnActivity is { FinishedAt: null } current)
                winMxWpnActivity = change(current);
    }

    private void CancelWinMxWpnWork()
    {
        if (winMxWpnActivity is { FinishedAt: null } active && winMxWpnOperation is { } operation)
        {
            winMxWpnActivity = active with { Phase = "cancelling" };
            operation.Cancel();
        }
        CancelRoom(RoomNetwork.WinMx, "WPN settings or protected route have been changed.");
    }
}
