using System.Net;
using System.Security.Cryptography;

namespace MultiTunnelDL.Core;

public sealed record AresSettings(bool Enabled, string Supernode = "", string Nickname = "MultiTunnelDL");
public sealed record AresFileVerifyInput(string? Path, string? Link, string? Sha256 = null);
public sealed record AresFileVerification(string Name, long Bytes, long ExpectedBytes, string ExpectedSha1,
    string? Sha1, string? Sha256, string? ExpectedSha256, string Outcome);
public sealed record AresSourceSelection(string? Link, string[]? Sources, bool AllowDiscovery = false,
    string? RouteId = null, string? ExpectedRevision = null);
public sealed record AresSelectedSources(string Name, string Sha1, long Bytes, string[] Sources, string DownloadLink)
{
    public bool AllowDiscovery { get; init; }
    public string? RouteId { get; init; }
    public string? Revision { get; init; }
}
public sealed class AresSourceSelectionChangedException(string revision) : IOException(
    "The Ares sources, replacement search or chosen route have been changed since the preview.")
{
    public string CurrentRevision { get; } = revision;
}
public sealed record AresFileSourcesLookup(string Name, string Sha1, long Size, string Query, string Supernode,
    string RouteId, string Route, string[] ExistingSources, string[] AddedSources, string? DownloadLink);

public sealed partial class Engine
{
    private CancellationTokenSource? aresOperation;

    public AresSettings GetAresSettings()
    {
        lock (gate) return state.Settings.Ares ?? new(false);
    }

    public static AresSettings GetSavedAresSettings() => Storage.Read().Settings.Ares ?? new(false);

    public AresSettings SetAresSettings(bool enabled, string? endpoint = null, string? name = null)
    {
        lock (gate)
        {
            var previous = state.Settings.Ares;
            endpoint = (endpoint ?? previous?.Supernode ?? "").Trim();
            name = (name ?? previous?.Nickname ?? "MultiTunnelDL").Trim();
            if (name.Length is < 4 or > 20 || name.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('_' or '-')))
                throw new FormatException(I18n.Diagnostic("For Ares, choose a nickname with 4 to 20 ASCII characters.", "13acb60b8dcd"));
            if (endpoint.Length > 0) endpoint = AresEndpoint(endpoint).ToString();
            var updated = new AresSettings(enabled, endpoint, name);
            if (updated == previous) return updated;
            state.Settings.Ares = updated;
            try { Storage.Save(state); }
            catch { state.Settings.Ares = previous; throw; }
            aresOperation?.Cancel();
            CancelRoom(RoomNetwork.Ares, "The Ares settings have been changed.");
            foreach (var job in state.Jobs.Where(job => job.Kind == "ares"))
                if (running.TryGetValue(job.Id, out var transfer) && !transfer.Cancellation.IsCancellationRequested)
                {
                    transfer.Reassign = true;
                    transfer.Cancellation.Cancel();
                }
            return updated;
        }
    }

    private static IPEndPoint AresEndpoint(string address) =>
        IPEndPoint.TryParse(address, out var endpoint) && Gnutella.PublicPeer(endpoint.Address, endpoint.Port) ? endpoint :
            throw new FormatException(I18n.Diagnostic("Specify a known Ares supernode as the public IPv4 address with TCP port.", "24d6fb2b5697"));

    private Profile? AresVpnCandidate() => state.Settings.Ares is { Enabled: true }
        ? Ed2kVpnCandidate(useHostVpn: true) ?? Ed2kVpnCandidate(useHostVpn: false) : null;

    private bool IsAresVpn(Profile? profile) => profile is not null && AresVpnCandidate()?.Id == profile.Id;

    private static string AresKey(AresTransferFile file) => FormattableString.Invariant($"ares:{file.Sha1}:{file.Size}");

    private async Task<string> DownloadAres(Transport route, DownloadItem job, Transfer transfer, string staging,
        Action<long, long?> progress, CancellationToken token)
    {
        var file = AresDownload.Describe(job.Url);
        AresSettings settings;
        string routeName;
        AresDownloadRun[] previous = [];
        var started = DateTimeOffset.UtcNow;
        string id = Guid.NewGuid().ToString("N");
        lock (gate)
        {
            settings = state.Settings.Ares ?? new(false);
            routeName = transfer.ProfileId == LauncherWindowsVpn ? hostNetwork?.InterfaceName ?? windowsLauncher.Name :
                TorrentRouteName(transfer.ProfileId);
            if (job.AresDownloadEvidence is { } history && (history.Rounds.Length > 0 || history.Id is not null) &&
                history.Size == file.Size && history.Sha1.Equals(file.Sha1, StringComparison.OrdinalIgnoreCase))
                previous = [.. history.PreviousRuns.TakeLast(2), CurrentAresRun(history)];
        }
        string outcome = "failed";
        AresDownloadRound[] priorRounds = [], latestRounds = [];
        AresRecoveryLookup? recovery = null;
        try
        {
            try { await Download(file); }
            catch (Exception error) when (error is AresDownload.NoSourcesException or AresDownload.IntegrityException && !token.IsCancellationRequested)
            {
                string reason = error is AresDownload.IntegrityException ? "sha1-mismatch" : "sources-exhausted";
                if (job.AresAllowDiscovery == false || !AllowsNetworkAction("ares","sources"))
                {
                    recovery = new("selected-sources-only", "", 0, DateTimeOffset.UtcNow) { Reason = reason };
                    throw;
                }
                if (settings is not { Enabled: true, Supernode.Length: > 0 }) throw;
                priorRounds = latestRounds;
                var replacements = await FindReplacements(reason);
                token.ThrowIfCancellationRequested();
                if (replacements.Length == 0) throw;
                await Download(file with { Peers = replacements });
            }
            outcome = "verified";
            lock (gate) job.Checksum = new("SHA1", file.Sha1.ToUpperInvariant(), true, DateTimeOffset.UtcNow);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { outcome = "cancelled"; throw; }
        finally
        {
            lock (gate)
            {
                var current = job.AresDownloadEvidence is { Id: var key } history && key == id ? history :
                    new AresDownloadEvidence(file.Sha1, file.Size, [])
                    { Id = id, RouteId = transfer.ProfileId, Route = routeName, StartedAt = started, PreviousRuns = previous, TransportRunId = transfer.TransportRunId };
                job.AresDownloadEvidence = current with
                { FinishedAt = DateTimeOffset.UtcNow, Outcome = outcome == "failed" ? current.Rounds.LastOrDefault()?.State ?? outcome : outcome, Recovery = recovery };
            }
        }
        return file.Name;

        Task Download(AresTransferFile source) => AresDownload.Save(route.OpenPeer, source, settings.Nickname, staging, progress, transfer.Pacer, token, report =>
        {
            latestRounds = [.. priorRounds, .. report.Rounds.Select(round => round with { Number = priorRounds.Length + round.Number,
                RetryReason = round.RetryReason ?? (recovery is null ? null : "new-peers") })];
            lock (gate) job.AresDownloadEvidence = report with
            {
                Id = id, RouteId = transfer.ProfileId, Route = routeName, StartedAt = started, PreviousRuns = previous,
                Rounds = latestRounds, Recovery = recovery, TransportRunId = transfer.TransportRunId
            };
        });

        async Task<IPEndPoint[]> FindReplacements(string reason)
        {
            IPEndPoint[] replacements = [];
            string code = "no-new-peers";
            int? resultsReturned = null, matchingPeers = null;
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
            deadline.CancelAfter(TimeSpan.FromSeconds(28));
            try
            {
                var node = AresEndpoint(settings.Supernode);
                byte[] query = AresSupernode.QueryBytes(Path.GetFileNameWithoutExtension(file.Name),
                    (ushort)RandomNumberGenerator.GetInt32(1, 65536));
                await using var stream = await route.OpenPeer(node, deadline.Token);
                var session = await AresSupernode.Connect(stream, node, settings.Nickname, deadline.Token);
                var hits = await session.Search(query, deadline.Token);
                resultsReturned = hits.Length;
                var matching = MatchingAresPeers(file, hits).Distinct().ToArray();
                matchingPeers = matching.Length;
                replacements = matching.Except(file.Peers).Take(8).ToArray();
                if (replacements.Length > 0) code = "peers-found";
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { code = "cancelled"; throw; }
            catch (Exception error) when (error is IOException or FormatException or InvalidDataException or System.Net.Sockets.SocketException or OperationCanceledException)
            { code = error is OperationCanceledException ? "timeout" : "lookup-failed"; }
            finally
            {
                recovery = new(code, settings.Supernode, replacements.Length, DateTimeOffset.UtcNow)
                { Reason = reason, ResultsReturned = resultsReturned, MatchingPeers = matchingPeers };
            }
            return replacements;
        }
    }

    public AresTransferReceipt AresRunReceipt(string taskId, string runId)
    {
        lock (gate) return FindAresRunReceipt(state, taskId, runId, running.GetValueOrDefault(taskId)?.TransportRunId);
    }

    internal static AresTransferReceipt SavedAresRunReceipt(string taskId, string runId) =>
        FindAresRunReceipt(Storage.Read(), taskId, runId, activeTransportId: null);

    private static AresTransferReceipt FindAresRunReceipt(State saved, string taskId, string runId, string? activeTransportId)
    {
        if (!Guid.TryParseExact(runId, "N", out var key)) throw new FormatException(I18n.Diagnostic("Enter the Ares transfer identifier.", "0fca74df3305"));
        string id = key.ToString("N");
        var job = saved.Jobs.Find(item => item.Id == taskId && item.Kind == "ares")
            ?? throw new FileNotFoundException(I18n.Diagnostic("The Ares order was not found.", "8d309ae8f9ec"));
        if (job.AresDownloadEvidence is not { } evidence) throw new FileNotFoundException(I18n.Diagnostic("No transfer document is stored for this Ares order.", "bb73774f63f9"));
        var current = CurrentAresRun(evidence);
        var receipt = current.Id == id || current.TransportRunId == id ? current :
            evidence.PreviousRuns.LastOrDefault(run => run.Id == id || run.TransportRunId == id)
            ?? throw new FileNotFoundException(I18n.Diagnostic("The Ares transfer is not stored for this order.", "6658f61cc1d0"));
        if (receipt.FinishedAt is null && receipt.StartedAt is not null && receipt.Outcome is null &&
            (activeTransportId is null || receipt.TransportRunId != activeTransportId))
            receipt = receipt with { Outcome = "interrupted" };
        return new(job.Id, evidence.Sha1, evidence.Size, CopyAresRun(receipt));
    }

    private static AresDownloadRun CurrentAresRun(AresDownloadEvidence evidence) =>
        new(evidence.RouteId, evidence.Route, evidence.StartedAt, evidence.Rounds, evidence.Id, evidence.FinishedAt, evidence.Outcome)
        { Recovery = evidence.Recovery, TransportRunId = evidence.TransportRunId };

    private static AresDownloadRun CopyAresRun(AresDownloadRun run) => run with { Rounds = CopyAresRounds(run.Rounds) };

    internal static string MergeAresLinks(string link, IEnumerable<SearchHit> alternatives)
    {
        var file = AresDownload.Describe(link, requirePeer: false);
        var peers = file.Peers.Concat(alternatives.Where(hit => hit.Kind == "ares").Select(hit =>
                AresDownload.Describe(hit.Link, requirePeer: false)).Where(source => source.Sha1 == file.Sha1 && source.Size == file.Size)
            .SelectMany(source => source.Peers)).Distinct().Take(8).ToArray();
        if (peers.Length == 0) return link;
        return AresLink.EncodeFile(file.Name, file.Size, Convert.FromHexString(file.Sha1), peers);
    }

    public Task<AresConnectReceipt> CheckAresSupernode(CancellationToken token) =>
        UseAresSupernode((session, _, _) => Task.FromResult(session.Receipt), token);

    public Task<AresSearchFile[]> SearchAres(string query, CancellationToken token)
    {
        RequireNetworkAction("ares","search");
        byte[] body = AresSupernode.QueryBytes(query, (ushort)RandomNumberGenerator.GetInt32(1, 65536));
        return UseAresSupernode((session, _, ct) => session.Search(body, ct), token);
    }

    public Task<AresFileSourcesLookup> FindAresFileSources(string link, string? query, CancellationToken token)
    {
        RequireNetworkAction("ares","sources");
        var file = AresDownload.Describe(link, requirePeer: false);
        var term = string.IsNullOrWhiteSpace(query) ? Path.GetFileNameWithoutExtension(file.Name) : query.Trim();
        byte[] body = AresSupernode.QueryBytes(term, (ushort)RandomNumberGenerator.GetInt32(1, 65536));
        return UseAresSupernode(async (session, route, ct) => MatchAresFileSources(file, term, session.Receipt.Supernode, route,
            await session.Search(body, ct)), token);
    }

    internal static AresFileSourcesLookup MatchAresFileSources(AresTransferFile file, string query, string supernode,
        RouteServiceChoice route, IEnumerable<AresSearchFile> hits)
    {
        var added = MatchingAresPeers(file, hits).Except(file.Peers).Take(8 - file.Peers.Length).ToArray();
        var peers = file.Peers.Concat(added).ToArray();
        string? link = peers.Length == 0 ? null : AresLink.EncodeFile(file.Name, file.Size, Convert.FromHexString(file.Sha1), peers);
        return new(file.Name, file.Sha1, file.Size, query, supernode, route.Id, route.Name,
            file.Peers.Select(peer => peer.ToString()).ToArray(), added.Select(peer => peer.ToString()).ToArray(), link);
    }

    private static IEnumerable<IPEndPoint> MatchingAresPeers(AresTransferFile file, IEnumerable<AresSearchFile> hits) =>
        hits.Where(hit => hit.Size == file.Size && hit.Sha1.Equals(file.Sha1, StringComparison.OrdinalIgnoreCase))
            .Select(hit => hit.Peer is { } address && IPEndPoint.TryParse(address, out var peer) && Gnutella.PublicPeer(peer.Address, peer.Port) ? peer : null)
            .OfType<IPEndPoint>();

    private async Task<SearchResults> SearchAresSources(string query, CancellationToken token)
    {
        var hits = await SearchAres(query, token);
        return new(hits.Select(file =>
            new SearchHit(file.Name, file.Peer is null ? "Ares Galaxy" : $"Ares Galaxy · {file.Nickname}", "ares",
                file.Link, file.Size, InfoHash: file.Sha1)
            {
                Media = SearchMedia.FromRelease(file.Name, attribute => attribute switch
                {
                    "language" => file.Language ?? "",
                    "artist" => file.Artist ?? "",
                    "resolution" when file.Height is > 0 => FormattableString.Invariant($"{file.Height}p"),
                    _ => ""
                })
            }).ToArray(), []);
    }

    public static async Task<AresFileVerification> VerifyAresFile(AresFileVerifyInput input, CancellationToken token)
    {
        var file = AresDownload.Describe(input.Link ?? throw new FormatException(I18n.Diagnostic("Specify a Ares file link.", "9754b371fe0d")), requirePeer: false);
        var path = input.Path ?? throw new FormatException(I18n.Diagnostic("Select a local file for verification.", "48c99a1d8e39"));
        var expected = ExpectedHash.Parse(input.Sha256);
        if (expected is not (null or { Algorithm: "SHA256" })) throw new FormatException("Specify a SHA-256 setpoint.");
        token.ThrowIfCancellationRequested();
        await using var stream = LocalShareFiles.Open(path);
        if (stream.Length != file.Size) return Result("size-mismatch");
        var checkedFile = await AresDownload.VerifyContent(stream, file.Sha1, token);
        if (checkedFile.Bytes != file.Size) return Result("size-mismatch");
        string outcome = !checkedFile.Sha1Matches ? "sha1-mismatch" : expected is not null &&
            !checkedFile.Sha256.Equals(expected.Digest, StringComparison.OrdinalIgnoreCase) ? "sha256-mismatch" : "verified";
        return Result(outcome, checkedFile.Sha1, checkedFile.Sha256);

        AresFileVerification Result(string outcome, string? first = null, string? second = null) =>
            new(Path.GetFileName(path), stream.Length, file.Size, file.Sha1, first, second, expected?.Digest, outcome);
    }

    public static AresSelectedSources SelectAresSources(AresSourceSelection request)
    {
        var file = AresDownload.Describe(request.Link ?? throw new FormatException(I18n.Diagnostic("Specify a Ares file link.", "9754b371fe0d")), requirePeer: false);
        if (request.Sources is not { Length: >= 1 and <= 8 } requested)
            throw new FormatException(I18n.Diagnostic("Select one to eight existing TCP sources of the file link.", "1ab5506ed45d"));
        var peers = new List<IPEndPoint>(requested.Length);
        foreach (var text in requested)
        {
            if (!IPEndPoint.TryParse(text, out var peer) || !file.Peers.Contains(peer) || peers.Contains(peer))
                throw new FormatException(I18n.Diagnostic("Select different TCP sources from the verified Ares link.", "e30d8d45c469"));
            peers.Add(peer);
        }
        string link = AresLink.EncodeFile(file.Name, file.Size, Convert.FromHexString(file.Sha1), peers.ToArray());
        var route = string.IsNullOrWhiteSpace(request.RouteId) ? null : request.RouteId.Trim();
        var data = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(new { link, request.AllowDiscovery, route }, Storage.Json);
        string revision = Convert.ToHexStringLower(SHA256.HashData(data));
        if (request.ExpectedRevision is { } reviewed && !reviewed.Equals(revision, StringComparison.OrdinalIgnoreCase))
            throw new AresSourceSelectionChangedException(revision);
        return new(file.Name, file.Sha1, file.Size, peers.Select(peer => peer.ToString()).ToArray(), link)
        { Revision = revision, RouteId = route, AllowDiscovery = request.AllowDiscovery };
    }

    public async Task<object> QueueAresSourceSelection(AresSourceSelection request, CancellationToken token)
    {
        if (request.ExpectedRevision is not { Length: 64 } revision || !revision.All(char.IsAsciiHexDigit))
            throw new FormatException(I18n.Diagnostic("Provide the version of the Ares source preview.", "53174984dc9c"));
        var approved = SelectAresSources(request);
        var drafts = await PrepareDownloads([new(approved.DownloadLink, Kind: "ares") { AresAllowDiscovery = approved.AllowDiscovery }], token);
        token.ThrowIfCancellationRequested();
        return QueuePreparedDownloads(drafts, [approved.RouteId], new(StartPaused: true));
    }

    public static string[] AresTransferSources(string link) =>
        AresDownload.Describe(link, requirePeer: false).Peers.Select(peer => peer.ToString()).ToArray();

    public static bool AresLinkHasTransferSources(string link)
    {
        try { return AresDownload.Describe(link, requirePeer: false).Peers.Length != 0; }
        catch (FormatException) { return false; }
    }

    private async Task<T> UseAresSupernode<T>(Func<AresSupernode, RouteServiceChoice, CancellationToken, Task<T>> action, CancellationToken token)
    {
        using var operation = CancellationTokenSource.CreateLinkedTokenSource(token, lifetime.Token);
        operation.CancelAfter(TimeSpan.FromSeconds(40));
        AresSettings settings;
        IPEndPoint endpoint;
        lock (gate)
        {
            settings = state.Settings.Ares ?? new(false);
            if (!settings.Enabled) throw new IOException(I18n.Diagnostic("Activate Ares and save a known supernode.", "f1f7fa57557b"));
            endpoint = AresEndpoint(settings.Supernode);
            if (aresOperation is not null) throw new IOException(I18n.Diagnostic("There is already a Ares process.", "ee05b9c67884"));
            aresOperation = operation;
        }
        try
        {
            using var filter = UseDomainFilter(DomainFilterUse.Torrent);
            return await UseProtectedLegacyTransport(async (route, choice) =>
            {
                using var setup = CancellationTokenSource.CreateLinkedTokenSource(operation.Token);
                setup.CancelAfter(TimeSpan.FromSeconds(14));
                await using var stream = await route.OpenPeer(endpoint, setup.Token);
                var session = await AresSupernode.Connect(stream, endpoint, settings.Nickname, setup.Token);
                return await action(session, choice, operation.Token);
            }, operation.Token);
        }
        catch (InvalidDataException error) { throw new IOException(error.Message, error); }
        finally { lock (gate) aresOperation = null; }
    }
}
