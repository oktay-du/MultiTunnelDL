using System.Security.Cryptography;
using System.Collections.Concurrent;
using System.Globalization;

namespace MultiTunnelDL.Core;

public sealed record ExternalNzbJob(string TrackingId, string NntpClient, string Client, string FileName,
    DateTimeOffset SubmittedAt, string? ExternalId, string Phase, string? RawStatus, int? Progress,
    string? Destination, DateTimeOffset? CheckedAt, string? HandoffRouteId, string? HandoffRouteName)
{
    public NzbBridgeEvidence? Bridge { get; init; }
    public string NntpRouteEvidence => Bridge is null ? "external-unobserved" :
        Bridge.Articles > 0 ? "vpn-bridge-observed" : "vpn-bridge-pending";
    public string? SearchSource { get; init; }
    public NzbMetadataAcquisition? NzbMetadata { get; init; }
    public string? ClientCategory { get; init; }
    public bool CanLinkExternalId => NntpClient == "sabnzbd" && Phase == "unconfirmed" && ExternalId is null;
    public bool LinkedManually { get; init; }
    public string? LinkedClientJobName { get; init; }
    public DateTimeOffset? LinkedClientAddedAt { get; init; }
    public ExternalNzbCheck? LastCheck { get; init; }
    public ExternalNzbCheck[] Checks { get; init; } = [];
}
public sealed record ExternalNzbRequest(string Client, string RequestId, string? Path = null, string? Link = null,
    string? Source = null, string? Sha256 = null, string? NzbReviewId = null);
public sealed record ExternalNzbSubmitResult(string RequestId, string State, bool Replay, ExternalNzbJob Job);
public sealed record ExternalNzbRequestReceipt(string RequestId, string Sha256, ExternalNzbJob Job);

public sealed class NzbHandoffConflictException : IOException
{
    internal NzbHandoffConflictException() : base(I18n.Diagnostic("The handover identifier already belongs to another NZB or client.", "bf159cab50e0")) { }
}

internal sealed record NzbRequestIdentity(string Id, string Sha256, string? LinkSha256 = null);
public sealed record ExternalNzbCheck(string Outcome, DateTimeOffset At, string RouteId, string? RouteName)
{
    public string? ObservedExternalId { get; init; }
    public string? ObservedPhase { get; init; }
    public int? ObservedProgress { get; init; }
    public string? ObservedDestination { get; init; }
}
public sealed record ExternalNzbBatchItem(string TrackingId, string Status, ExternalNzbJob? Job, string? Detail = null);
public sealed record ExternalNzbSyncResult(ExternalNzbJob Job, bool Found, string? Note = null)
{
    public bool Conflict { get; init; }
}
public sealed record SabNzbLinkPreview(string TrackingId, string ExternalId, string Client, string SubmittedName,
    DateTimeOffset SubmittedAt, string? ClientJobName, DateTimeOffset? ClientAddedAt, string? Phase, string? Category,
    string RouteId, string? RouteName, string? Revision, string? Note)
{
    public bool Found => Revision is not null;
}

public sealed partial class Engine
{
    private readonly SemaphoreSlim externalNzbRequests = new(1, 1);

    public async Task<ExternalNzbSubmitResult> SubmitExternalNzb(ExternalNzbRequest request, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(request.Client)) throw new FormatException(I18n.Diagnostic("Select an external NZB client.", "2585780d59d3"));
        var id = NzbRequestId(request.RequestId);
        bool fromFile = !string.IsNullOrWhiteSpace(request.Path);
        if (fromFile == !string.IsNullOrWhiteSpace(request.Link) || fromFile && request.Source is not null)
            throw new FormatException(I18n.Diagnostic("Provide a local NZB file or an NZB link for handover.", "ce58d8b1263c"));
        if (request.NzbReviewId is { } reviewId && (fromFile || string.IsNullOrWhiteSpace(request.Source) ||
            !Guid.TryParseExact(reviewId, "N", out _)))
            throw new FormatException(I18n.Diagnostic("For an NZB preview, specify the link, provider and valid preview identifier.", "057162c51fa3"));
        string target = NzbClient(request.Client);
        if (target.Length == 0) throw new FormatException(I18n.Diagnostic("Select an external NZB client.", "2585780d59d3"));
        var service = BridgeTarget(target) ?? GetService(target);
        if (service.Kind is not ("sabnzbd" or "nzbget")) throw new FormatException(I18n.Diagnostic("Select SABnzbd or NCBGet as the destination.", "420ed1a424f8"));
        byte[] data;
        string name;
        string? linkSha256 = null;
        HeldIndexerNzb? reviewed = null;
        NzbMetadataAcquisition? metadata = null;
        if (!fromFile)
        {
            ValidateNzbDigest(request.Sha256);
            linkSha256 = DigestNzbLink(request.Link!);
            token.ThrowIfCancellationRequested();
            if (request.Sha256 is { } expected && ReadNzbRequest(service, null, request.Source,
                new(id, expected.ToLowerInvariant(), linkSha256), requireLink: true) is { } previousReceipt)
                return Result(previousReceipt, replay: true);
            if (request.NzbReviewId is { } expectedReview)
            {
                reviewed = ReadHeldIndexerNzb(request.Link!, request.Source!, expectedReview, request.Sha256, token);
                (data, name) = (reviewed.Data, reviewed.Name);
            }
            else (data, name, metadata) = await ReadLinkedNzb(request.Link!, request.Source, token);
            RequireNzbDigest(data, request.Sha256);
        }
        else
        {
            data = await ReadReviewedNzb(request.Path!, request.Sha256, token);
            name = Usenet.UncompressedName(Path.GetFileName(request.Path!));
        }
        Services.CheckNzb(data);
        name = Services.NzbFileName(name);
        var identity = new NzbRequestIdentity(id, Convert.ToHexStringLower(SHA256.HashData(data)), linkSha256);
        await externalNzbRequests.WaitAsync(token);
        bool held = true;
        void ReleaseReservation()
        {
            if (!held) return;
            held = false;
            externalNzbRequests.Release();
        }
        try
        {
            if (ReadNzbRequest(service, name, request.Source, identity) is { } prior) return Result(prior, replay: true);
            lock (gate)
                if (BridgeTarget(service.Name) != service && !state.Services.Contains(service))
                    throw new IOException(I18n.Diagnostic("The selected NZB client has been changed since the start of the order.", "1c5e8bdfe107"));
            bool managed = UseNzbBridge(service);
            using var external = managed ? null : UnmanagedNetworkOperation("Launcher VPN cannot secure external NCB clients.");
            try
            {
                if (managed) await SendBridgedNzb(service, data, name, request.Source, token, identity, reviewed, metadata, ReleaseReservation);
                else if (service.Kind == "nzbget") await SendTrackedNzbGet(service, data, name, request.Source, token, identity, reviewed, metadata);
                else await SendTrackedSabNzb(service, data, name, request.Source, token, identity, reviewed, metadata);
            }
            catch (Exception error) when (!token.IsCancellationRequested && !lifetime.IsCancellationRequested &&
                (ProbeError(error) || error is System.Text.Json.JsonException))
            {
                if (ReadNzbRequest(service, name, request.Source, identity) is not { } saved) throw;
                return Result(saved, replay: false);
            }
            var recorded = ReadNzbRequest(service, name, request.Source, identity) ?? throw new IOException(I18n.Diagnostic("The handover document is missing.", "7d100b4ce6a0"));
            return Result(recorded, replay: false);
        }
        finally { ReleaseReservation(); }

        ExternalNzbSubmitResult Result(ExternalNzbJob job, bool replay) =>
            new(id, job.Phase is "unconfirmed" or "rejected" or "failed" or "stopped" ? job.Phase : "recorded", replay, job);
    }

    internal static string DigestNzbLink(string link) => Convert.ToHexStringLower(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(link)));

    private ExternalNzbJob? ReadNzbRequest(Service service, string? file, string? source, NzbRequestIdentity identity, bool requireLink = false)
    {
        lock (gate)
        {
            var match = FindNzbRequest(state, identity.Id);
            if (match is null) return null;
            var (endpoint, request, job) = match.Value;
            if (job.NntpClient != service.Kind || !job.Client.Equals(service.Name, StringComparison.OrdinalIgnoreCase) ||
                endpoint != service.Url || file is not null && job.FileName != file || request.Sha256 != identity.Sha256 ||
                !string.Equals(job.SearchSource, source, StringComparison.OrdinalIgnoreCase))
                throw new NzbHandoffConflictException();
            if (requireLink && request.LinkSha256 != identity.LinkSha256) return null;
            return job;
        }
    }

    public ExternalNzbRequestReceipt ExternalNzbReceipt(string requestId)
    {
        lock (gate)
        {
            var receipt = DescribeNzbReceipt(state, NzbRequestId(requestId));
            return receipt with { Job = WithLiveConnection(receipt.Job) };
        }
    }

    internal static ExternalNzbRequestReceipt SavedExternalNzbReceipt(string requestId) =>
        DescribeNzbReceipt(Storage.Read(), NzbRequestId(requestId));

    private static string NzbRequestId(string? id) => id is { Length: > 0 and <= 96 } &&
        id.All(character => char.IsAsciiLetterOrDigit(character) || character is '-' or '_') ? id :
        throw new FormatException(I18n.Diagnostic("Indicate a valid handover identifier of up to 96 characters.", "f48dd29e0ed0"));

    private static ExternalNzbRequestReceipt DescribeNzbReceipt(State state, string requestId)
    {
        var match = FindNzbRequest(state, requestId) ?? throw new FormatException(I18n.Diagnostic("No stored NZB transfer for this identifier.", "b6ef5542c359"));
        return new(requestId, match.Request.Sha256, match.Job);
    }

    private static (string Endpoint, NzbRequestIdentity Request, ExternalNzbJob Job)? FindNzbRequest(State state, string id)
    {
        var nzbGet = state.NzbGetHandoffs.Where(entry => entry.Request?.Id == id)
            .Select(entry => (entry.Endpoint, Request: entry.Request!, Job: NzbGetView(entry.Job)));
        var sab = state.SabNzbHandoffs.Where(entry => entry.Request?.Id == id)
            .Select(entry => (entry.Endpoint, Request: entry.Request!, Job: SabNzbView(entry.Job)));
        var matches = nzbGet.Concat(sab).Take(2).ToArray();
        return matches.Length switch
        {
            0 => null,
            1 => matches[0],
            _ => throw new NzbHandoffConflictException()
        };
    }

    public ExternalNzbJob[] ExternalNzbJobs()
    {
        lock (gate) return ExternalNzbJobs(state).Select(WithLiveConnection).ToArray();
    }

    public static ExternalNzbJob[] SavedExternalNzbJobs() => ExternalNzbJobs(Storage.Read());

    public ExternalNzbJob ExternalNzbJobById(string trackingId)
    {
        lock (gate) return WithLiveConnection(FindExternalNzbJob(state, trackingId));
    }

    internal static ExternalNzbJob SavedExternalNzbJobById(string trackingId) => FindExternalNzbJob(Storage.Read(), trackingId);

    private static ExternalNzbJob FindExternalNzbJob(State saved, string trackingId)
    {
        if (!Guid.TryParseExact(trackingId, "N", out var parsed)) throw new FormatException(I18n.Diagnostic("Enter a valid NZB order identifier.", "beede9e70178"));
        var matches = EnumerateExternalNzbJobs(saved).Where(job => job.TrackingId == parsed.ToString("N")).Take(2).ToArray();
        return matches.Length switch
        {
            1 => matches[0],
            0 => throw new FileNotFoundException(I18n.Diagnostic("No handover document is stored for this NZB order identifier.", "4d863150911f")),
            _ => throw new NzbHandoffConflictException()
        };
    }

    private static ExternalNzbJob[] ExternalNzbJobs(State state) => EnumerateExternalNzbJobs(state)
        .OrderByDescending(job => job.SubmittedAt).ToArray();

    private static IEnumerable<ExternalNzbJob> EnumerateExternalNzbJobs(State state) => state.NzbGetHandoffs.Select(receipt => NzbGetView(receipt.Job))
        .Concat(state.SabNzbHandoffs.Select(receipt => SabNzbView(receipt.Job)));

    public async Task<ExternalNzbSyncResult> RefreshExternalNzbJob(string trackingId, CancellationToken token)
    {
        bool sab;
        lock (gate) sab = state.SabNzbHandoffs.Any(receipt => receipt.Job.TrackingId == trackingId);
        if (sab)
        {
            var result = await RefreshSabNzbJob(trackingId, token);
            return new(SabNzbView(result.Job), result.Found, result.Note) { Conflict = result.Conflict };
        }
        var nzbGet = await RefreshNzbGetJob(trackingId, token);
        return new(NzbGetView(nzbGet.Job), nzbGet.Found, nzbGet.Note) { Conflict = nzbGet.Conflict };
    }

    public async Task<SabNzbLinkPreview> PreviewSabNzbLink(string trackingId, string externalId, CancellationToken token)
    {
        var result = await RefreshSabNzbJob(trackingId, token, externalId.Trim(), previewOnly: true);
        return result.Preview ?? throw new IOException(I18n.Diagnostic("No assignment preview is available for this transfer.", "f860f48095c7"));
    }

    public async Task<ExternalNzbSyncResult> LinkSabNzbJob(string trackingId, string externalId, CancellationToken token,
        string? expectedRevision = null)
    {
        var result = await RefreshSabNzbJob(trackingId, token, externalId.Trim(), expectedRevision: expectedRevision);
        return new(SabNzbView(result.Job), result.Found, result.Note) { Conflict = result.Conflict };
    }

    private sealed record ExternalNzbClient(string Kind, string Endpoint, string Name);

    public async Task<ExternalNzbBatchItem[]> RefreshExternalNzbJobs(string[] trackingIds, CancellationToken token)
    {
        if (trackingIds.Length is < 1 or > 20 || trackingIds.Any(id => string.IsNullOrWhiteSpace(id) || id.Length > 128 || id.Any(char.IsControl)))
            throw new FormatException(I18n.Diagnostic("Provide the NZB handover identifiers stored in the dataset 1 to 20.", "50957cb5c8b6"));
        var requested = trackingIds.Distinct(StringComparer.Ordinal).ToArray();
        var output = new ConcurrentDictionary<string, ExternalNzbBatchItem>(StringComparer.Ordinal);
        var clients = new Dictionary<ExternalNzbClient, List<string>>();
        lock (gate)
        {
            foreach (var id in requested)
            {
                var sab = state.SabNzbHandoffs.Find(item => item.Job.TrackingId == id);
                var nzb = state.NzbGetHandoffs.Find(item => item.Job.TrackingId == id);
                if (sab is not null && nzb is not null)
                {
                    output[id] = new(id, "correlation-error", null, "The transfer identifier is stored several times.");
                    continue;
                }
                if (sab?.Job.Bridge is not null || nzb?.Job.Bridge is not null)
                {
                    output[id] = new(id, "found", sab is null ? NzbGetView(nzb!.Job) : SabNzbView(sab.Job));
                    continue;
                }
                var client = sab is not null ? new ExternalNzbClient("sabnzbd", sab.Endpoint, sab.Job.Client) :
                    nzb is not null ? new ExternalNzbClient("nzbget", nzb.Endpoint, nzb.Job.Client) : null;
                if (client is null)
                {
                    output[id] = new(id, "unknown-tracking-id", null, "The transfer is not stored.");
                    continue;
                }
                if (!clients.TryGetValue(client, out var selected)) clients.Add(client, selected = []);
                selected.Add(id);
            }
        }

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(45));
        try
        {
            await Parallel.ForEachAsync(clients, new ParallelOptions { CancellationToken = deadline.Token, MaxDegreeOfParallelism = 2 },
                RefreshClient);
        }
        catch (OperationCanceledException) when (deadline.IsCancellationRequested && !token.IsCancellationRequested) { }
        token.ThrowIfCancellationRequested();
        return requested.Select(id => output.TryGetValue(id, out var item) ? item :
            deadline.IsCancellationRequested ? new(id, "timeout", null, "This comparison was not completed before the deadline.") :
            new(id, "unknown-tracking-id", null, "The transfer is no longer stored.")).ToArray();

        async ValueTask RefreshClient(KeyValuePair<ExternalNzbClient, List<string>> group, CancellationToken ct)
        {
            var serial = group.Key.Kind == "sabnzbd" ? sabNzbSync : nzbGetSync;
            await serial.WaitAsync(ct);
            try
            {
                Service? service;
                Dictionary<string, ExternalNzbJob> prior;
                lock (gate)
                {
                    service = state.Services.FirstOrDefault(item => item.Kind == group.Key.Kind && item.Url == group.Key.Endpoint &&
                        item.Name.Equals(group.Key.Name, StringComparison.OrdinalIgnoreCase));
                    prior = ExternalNzbJobs(state).Where(job => group.Value.Contains(job.TrackingId, StringComparer.Ordinal))
                        .ToDictionary(job => job.TrackingId, StringComparer.Ordinal);
                }
                if (service is null)
                {
                    foreach (var job in prior.Values)
                        output[job.TrackingId] = new(job.TrackingId, "service-unavailable", job, "The original NCB client is not set up.");
                    return;
                }
                try
                {
                    var results = service.Kind == "sabnzbd" ? await SyncSabNzbBatch(service, group.Value, ct) :
                        await SyncNzbGetBatch(service, group.Value, ct);
                    foreach (var item in results) output[item.TrackingId] = item;
                }
                catch (Exception error) when (!ct.IsCancellationRequested &&
                    (ProbeError(error) || error is UnauthorizedAccessException))
                {
                    string detail = error is OperationCanceledException ? "The matching has reached the time limit." :
                        "The client match could not be completed.";
                    foreach (var job in prior.Values) output[job.TrackingId] = new(job.TrackingId, "lookup-failed", job, detail);
                }
            }
            finally { serial.Release(); }
        }
    }

    private async Task<ExternalNzbBatchItem[]> SyncNzbGetBatch(Service service, List<string> selected, CancellationToken token)
    {
        NzbGetHandoff[] receipts;
        lock (gate) receipts = state.NzbGetHandoffs.Where(item => selected.Contains(item.Job.TrackingId, StringComparer.Ordinal)).ToArray();
        var (found, route) = await ThroughService(Services.Url(service.Url), async (http, observed, ct) =>
            (await Services.ReadNzbGetStates(service, http, receipts.Select(item => item.Job.TrackingId).ToArray(), ct), observed),
            token, timeLimit: TimeSpan.FromSeconds(15));
        List<NzbGetHandoff> updated = [];
        List<ExternalNzbBatchItem> output = [];
        foreach (var receipt in receipts)
        {
            var sync = ApplyNzbGetObservation(receipt.Job, found.GetValueOrDefault(receipt.Job.TrackingId), route,
                NzbHandoffRouteName(route), DateTimeOffset.UtcNow);
            updated.Add(receipt with { Job = sync.Job });
            output.Add(new(sync.Job.TrackingId, sync.Job.LastCheck!.Outcome, NzbGetView(sync.Job), sync.Note));
        }
        lock (gate)
        {
            RequireCurrentNzbService(service, token);
            SaveNzbHandoffs(state.NzbGetHandoffs, updated, item => item.Job.TrackingId);
        }
        return [.. output];
    }

    private async Task<ExternalNzbBatchItem[]> SyncSabNzbBatch(Service service, List<string> selected, CancellationToken token)
    {
        SabNzbHandoff[] receipts;
        lock (gate) receipts = state.SabNzbHandoffs.Where(item => selected.Contains(item.Job.TrackingId, StringComparer.Ordinal)).ToArray();
        var ids = receipts.Select(item => item.Job.ExternalId).OfType<string>().Where(Services.IsSabNzoId)
            .Distinct(StringComparer.Ordinal).ToArray();
        List<SabNzbHandoff> updated = [];
        List<ExternalNzbBatchItem> output = [];
        var (found, route) = ids.Length == 0 ? (new Dictionary<string, Services.NzbLookup<Services.SabNzbState>>(), "") :
            await ThroughService(Services.Url(service.Url), async (http, observed, ct) =>
                (await Services.ReadSabNzbStates(service, http, ids, ct), observed), token, timeLimit: TimeSpan.FromSeconds(15));
        foreach (var receipt in receipts)
        {
            if (receipt.Job.ExternalId is not string id || !Services.IsSabNzoId(id))
            {
                output.Add(new(receipt.Job.TrackingId, receipt.Job.Phase == "rejected" ? "rejected" : "id-required",
                    SabNzbView(receipt.Job), "No valid SABnzbd order number is stored for this transfer."));
                continue;
            }
            var sync = ApplySabNzbObservation(receipt.Job, id, found.GetValueOrDefault(id), route);
            updated.Add(receipt with { Job = sync.Job });
            output.Add(new(sync.Job.TrackingId, sync.Job.LastCheck!.Outcome, SabNzbView(sync.Job), sync.Note));
        }
        lock (gate)
        {
            RequireCurrentNzbService(service, token);
            SaveNzbHandoffs(state.SabNzbHandoffs, updated, item => item.Job.TrackingId);
        }
        return [.. output];
    }

    internal static NzbGetSyncResult ApplyNzbGetObservation(NzbGetJob previous, Services.NzbLookup<Services.NzbGetState>? lookup,
        string route, string? routeName, DateTimeOffset at)
    {
        if (lookup?.Error is string error)
            return WithoutMatch(lookup.LookupFailed ? "lookup-failed" : "correlation-error", error);
        if (lookup?.State is not { } status)
            return WithoutMatch("not-listed", "NCBGet did not report the order in the queue or in the visible course.");
        if (previous.Phase == "rejected" || previous.NzbId is int known && known != status.Id)
            return WithoutMatch("correlation-error", "NCBGet has reported a different order number for this handover identifier.", status.Id);

        var check = new ExternalNzbCheck("found", at, route, routeName)
        {
            ObservedExternalId = status.Id.ToString(CultureInfo.InvariantCulture), ObservedPhase = status.Phase,
            ObservedProgress = status.Progress, ObservedDestination = status.Destination
        };
        return new(previous with
        {
            NzbId = status.Id, Phase = status.Phase, RawStatus = status.RawStatus, Progress = status.Progress,
            Destination = status.Destination, ClientCategory = status.Category ?? previous.ClientCategory,
            CheckedAt = check.At, LastCheck = check, Checks = AppendExternalNzbCheck(previous.Checks, previous.LastCheck, check)
        }, true);

        NzbGetSyncResult WithoutMatch(string outcome, string note, int? observedId = null)
        {
            var attempted = new ExternalNzbCheck(outcome, at, route, routeName)
            { ObservedExternalId = observedId?.ToString(CultureInfo.InvariantCulture) };
            return new(previous with
            { LastCheck = attempted, Checks = AppendExternalNzbCheck(previous.Checks, previous.LastCheck, attempted) },
                false, note) { Conflict = outcome == "correlation-error" };
        }
    }

    private void RequireCurrentNzbService(Service service, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!state.Services.Contains(service))
            throw new IOException(I18n.Diagnostic("The NZB service used was changed during the process.", "8cfa486bc10f"));
    }

    private SabNzbSyncResult ApplySabNzbObservation(SabNzbJob previous, string id,
        Services.NzbLookup<Services.SabNzbState>? lookup, string route)
    {
        var status = lookup?.State;
        string? note = lookup?.Error;
        string outcome = status is null ? "not-listed" : "found";
        if (note is not null) outcome = lookup!.LookupFailed ? "lookup-failed" : "correlation-error";
        else if (status is not null && previous.LinkedManually &&
            (previous.LinkedClientAddedAt is { } added && status.AddedAt is { } observed && added != observed ||
             previous.LinkedClientJobName is { } name && status.Name is { } observedName &&
             !name.Equals(observedName, StringComparison.OrdinalIgnoreCase)))
        {
            outcome = "correlation-error";
            note = "SABnzbd reports a different name or time of addition to this order number.";
        }

        var check = new ExternalNzbCheck(outcome, DateTimeOffset.UtcNow, route, NzbHandoffRouteName(route))
        {
            ObservedExternalId = status is null ? null : id, ObservedPhase = status?.Phase,
            ObservedProgress = status?.Progress, ObservedDestination = status?.Destination
        };
        var recorded = previous with { LastCheck = check, Checks = AppendExternalNzbCheck(previous.Checks, previous.LastCheck, check) };
        if (status is null || outcome != "found")
            return new(recorded, false, note) { Conflict = outcome == "correlation-error" };
        return new(recorded with
        {
            ExternalId = id, Phase = status.Phase, RawStatus = status.RawStatus, Progress = status.Progress,
            Destination = status.Destination, ClientCategory = status.Category ?? previous.ClientCategory,
            CheckedAt = check.At, LinkedManually = previous.LinkedManually || previous.ExternalId is null,
            LinkedClientJobName = previous.ExternalId is null ? status.Name : previous.LinkedClientJobName,
            LinkedClientAddedAt = previous.ExternalId is null ? status.AddedAt : previous.LinkedClientAddedAt
        }, true);
    }

    private const int ExternalNzbCheckLimit = 12;

    private static ExternalNzbCheck[] AppendExternalNzbCheck(ExternalNzbCheck[] history, ExternalNzbCheck? previous, ExternalNzbCheck next) =>
        [.. RecentExternalNzbChecks(history, previous).TakeLast(ExternalNzbCheckLimit - 1), next];

    private static ExternalNzbCheck[] RecentExternalNzbChecks(ExternalNzbCheck[] history, ExternalNzbCheck? last) =>
        last is not null && history.LastOrDefault() != last ? [.. history.TakeLast(ExternalNzbCheckLimit - 1), last] :
            history.TakeLast(ExternalNzbCheckLimit).ToArray();

    private static ExternalNzbJob NzbGetView(NzbGetJob job) => new(job.TrackingId, job.NntpClient, job.Client,
        job.FileName, job.SubmittedAt, job.NzbId?.ToString(CultureInfo.InvariantCulture), job.Phase, job.RawStatus,
        job.Progress, job.Destination, job.CheckedAt, job.HandoffRouteId, job.HandoffRouteName)
        {
            Bridge = job.Bridge, SearchSource = job.SearchSource, ClientCategory = job.ClientCategory, LastCheck = job.LastCheck, NzbMetadata = job.NzbMetadata?.Copy(),
            Checks = RecentExternalNzbChecks(job.Checks, job.LastCheck)
        };

    private static ExternalNzbJob SabNzbView(SabNzbJob job) => new(job.TrackingId, "sabnzbd", job.Client, job.FileName,
        job.SubmittedAt, job.ExternalId, job.Phase, job.RawStatus, job.Progress, job.Destination, job.CheckedAt,
        job.HandoffRouteId, job.HandoffRouteName)
        {
            Bridge = job.Bridge, SearchSource = job.SearchSource, ClientCategory = job.ClientCategory, LinkedManually = job.LinkedManually, NzbMetadata = job.NzbMetadata?.Copy(),
            LinkedClientJobName = job.LinkedClientJobName, LinkedClientAddedAt = job.LinkedClientAddedAt, LastCheck = job.LastCheck,
            Checks = RecentExternalNzbChecks(job.Checks, job.LastCheck)
        };

    private string? NzbHandoffRouteName(string route)
    {
        lock (gate) return route == "local" ? "Loopback" : ConnectionRouteName(route);
    }

    private void SaveNzbHandoff<T>(List<T> list, T entry, Func<T, string> key) where T : class =>
        SaveNzbHandoffs(list, [entry], key);

    private void SaveNzbHandoffs<T>(List<T> list, IReadOnlyList<T> updates, Func<T, string> key) where T : class
    {
        if (updates.Count == 0) return;
        lock (gate)
        {
            int savedCount = list.Count;
            List<(int Index, T Previous)> replaced = [];
            foreach (var entry in updates)
            {
                var trackingId = key(entry);
                int index = list.FindIndex(item => key(item) == trackingId);
                if (index < 0) list.Add(entry);
                else
                {
                    replaced.Add((index, list[index]));
                    list[index] = entry;
                }
            }
            try { Storage.Save(state); }
            catch
            {
                for (int index = replaced.Count - 1; index >= 0; index--)
                    list[replaced[index].Index] = replaced[index].Previous;
                list.RemoveRange(savedCount, list.Count - savedCount);
                throw;
            }
        }
    }
}
