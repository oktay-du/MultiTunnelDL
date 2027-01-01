namespace MultiTunnelDL.Core;

public sealed record NzbGetSubmission(string Client, int Id, string TrackingId)
{
    public string NntpClient => "nzbget";
    public string? HandoffRouteId { get; init; }
    public string? HandoffRouteName { get; init; }
}

public sealed record NzbGetJob(string TrackingId, string Client, string FileName, DateTimeOffset SubmittedAt,
    int? NzbId = null, string Phase = "unconfirmed", string? RawStatus = null, int? Progress = null,
    string? Destination = null, DateTimeOffset? CheckedAt = null)
{
    public string NntpClient => "nzbget";
    public string? HandoffRouteId { get; init; }
    public string? HandoffRouteName { get; init; }
    public NzbBridgeEvidence? Bridge { get; init; }
    public string? SearchSource { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public NzbMetadataAcquisition? NzbMetadata { get; init; }
    public string? ClientCategory { get; init; }
    public ExternalNzbCheck? LastCheck { get; init; }
    public ExternalNzbCheck[] Checks { get; init; } = [];
}

public sealed record NzbGetSyncResult(NzbGetJob Job, bool Found, string? Note = null)
{
    public bool Conflict { get; init; }
}
internal sealed record NzbGetHandoff(string Endpoint, NzbGetJob Job, NzbRequestIdentity? Request = null);

public sealed partial class Engine
{
    private readonly SemaphoreSlim nzbGetSync = new(1, 1);

    public NzbGetJob[] NzbGetJobs()
    {
        lock (gate) return NzbGetJobs(state);
    }

    public static NzbGetJob[] SavedNzbGetJobs() => NzbGetJobs(Storage.Read());

    private static NzbGetJob[] NzbGetJobs(State state) => state.NzbGetHandoffs.Select(receipt => receipt.Job)
        .OrderByDescending(job => job.SubmittedAt).ToArray();

    public async Task<NzbGetSyncResult> RefreshNzbGetJob(string trackingId, CancellationToken token)
    {
        await nzbGetSync.WaitAsync(token);
        try
        {
            NzbGetHandoff receipt;
            Service service;
            lock (gate)
            {
                receipt = state.NzbGetHandoffs.FirstOrDefault(item => item.Job.TrackingId == trackingId)
                    ?? throw new FormatException(I18n.Diagnostic("Unknown NCBGet handover.", "6be08fe51da6"));
                if (receipt.Job.Bridge is not null) return new(receipt.Job, true);
                service = state.Services.FirstOrDefault(item => item.Kind == "nzbget" && item.Url == receipt.Endpoint &&
                    item.Name.Equals(receipt.Job.Client, StringComparison.OrdinalIgnoreCase))
                    ?? throw new IOException(I18n.Diagnostic("The NCBGet service originally used is no longer in place.", "dd5d26431f7d"));
            }
            var (results, route) = await ThroughService(Services.Url(receipt.Endpoint), async (http, observed, ct) =>
                (await Services.ReadNzbGetStates(service, http, [trackingId], ct), observed), token);
            var sync = ApplyNzbGetObservation(receipt.Job, results.GetValueOrDefault(trackingId), route,
                NzbHandoffRouteName(route), DateTimeOffset.UtcNow);
            lock (gate)
            {
                RequireCurrentNzbService(service, token);
                SaveNzbHandoff(state.NzbGetHandoffs, receipt with { Job = sync.Job }, item => item.Job.TrackingId);
            }
            return sync;
        }
        finally { nzbGetSync.Release(); }
    }

    private async Task<NzbGetSubmission> SendTrackedNzbGet(Service service, byte[] data, string file, string? searchSource,
        CancellationToken token, NzbRequestIdentity? identity = null, HeldIndexerNzb? reviewed = null, NzbMetadataAcquisition? metadata = null)
    {
        await nzbGetSync.WaitAsync(token);
        try
        {
            return await ThroughService(Services.Url(service.Url), async (http, route, ct) =>
            {
                var job = new NzbGetJob(Guid.NewGuid().ToString("N"), service.Name, file, DateTimeOffset.UtcNow)
                {
                    HandoffRouteId = route,
                    HandoffRouteName = NzbHandoffRouteName(route), SearchSource = searchSource,
                    NzbMetadata = reviewed is null ? metadata : reviewed.Metadata with { ReusedReview = true }
                };
                var receipt = new NzbGetHandoff(service.Url, job, identity);
                // Save the correlation before the request so a lost response can be reconciled without another append.
                lock (gate)
                {
                    RequireCurrentNzbService(service, ct);
                    if (reviewed is not null) RequireHeldIndexerNzb(reviewed);
                    SaveNzbHandoff(state.NzbGetHandoffs, receipt, item => item.Job.TrackingId);
                }
                int id;
                try { id = await Services.AppendNzbGet(service, http, data, file, job.TrackingId, ct); }
                catch (Services.NzbGetRejectedException)
                {
                    SaveNzbHandoff(state.NzbGetHandoffs, receipt with { Job = job with { Phase = "rejected" } }, item => item.Job.TrackingId);
                    throw;
                }
                catch (Exception error) when (!token.IsCancellationRequested && !lifetime.IsCancellationRequested && ProbeError(error))
                {
                    throw new IOException(I18n.Diagnostic("NCBGet has not confirmed the handover; the entry can be cross-checked in the NCBGet history.", "86c86a2b7958"), error);
                }
                SaveNzbHandoff(state.NzbGetHandoffs, receipt with { Job = job with { NzbId = id, Phase = "queued" } }, item => item.Job.TrackingId);
                return new NzbGetSubmission(service.Name, id, job.TrackingId)
                {
                    HandoffRouteId = job.HandoffRouteId,
                    HandoffRouteName = job.HandoffRouteName
                };
            }, token);
        }
        finally { nzbGetSync.Release(); }
    }

}
