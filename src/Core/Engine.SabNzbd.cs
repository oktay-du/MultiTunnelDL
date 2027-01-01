using System.Security.Cryptography;
using System.Text.Json;

namespace MultiTunnelDL.Core;

public sealed record SabNzbSubmission(string Client, string[] Ids, string TrackingId)
{
    public string NntpClient => "sabnzbd";
    public string? HandoffRouteId { get; init; }
    public string? HandoffRouteName { get; init; }
}

internal sealed record SabNzbJob(string TrackingId, string Client, string FileName, DateTimeOffset SubmittedAt,
    string? ExternalId = null, string Phase = "unconfirmed", string? RawStatus = null, int? Progress = null,
    string? Destination = null, DateTimeOffset? CheckedAt = null, string? HandoffRouteId = null, string? HandoffRouteName = null)
{
    public NzbBridgeEvidence? Bridge { get; init; }
    public string? SearchSource { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public NzbMetadataAcquisition? NzbMetadata { get; init; }
    public string? ClientCategory { get; init; }
    public bool LinkedManually { get; init; }
    public string? LinkedClientJobName { get; init; }
    public DateTimeOffset? LinkedClientAddedAt { get; init; }
    public ExternalNzbCheck? LastCheck { get; init; }
    public ExternalNzbCheck[] Checks { get; init; } = [];
}
internal sealed record SabNzbHandoff(string Endpoint, SabNzbJob Job, NzbRequestIdentity? Request = null);
internal sealed record SabNzbSyncResult(SabNzbJob Job, bool Found, string? Note = null, SabNzbLinkPreview? Preview = null, bool Conflict = false);

public sealed partial class Engine
{
    private readonly SemaphoreSlim sabNzbSync = new(1, 1);

    private async Task<SabNzbSyncResult> RefreshSabNzbJob(string trackingId, CancellationToken token,
        string? selectedId = null, bool previewOnly = false, string? expectedRevision = null)
    {
        if (selectedId is not null && !Services.IsSabNzoId(selectedId)) throw new FormatException(I18n.Diagnostic("Invalid SABnzbd order number.", "c1092e56595b"));
        if (expectedRevision is not null && (expectedRevision.Length != 64 || !expectedRevision.All(Uri.IsHexDigit)))
            throw new FormatException(I18n.Diagnostic("Invalid version of the SABnzbd preview.", "41fc78333c46"));
        await sabNzbSync.WaitAsync(token);
        try
        {
            SabNzbHandoff receipt;
            Service service;
            string? externalId;
            lock (gate)
            {
                receipt = state.SabNzbHandoffs.FirstOrDefault(item => item.Job.TrackingId == trackingId)
                    ?? throw new FormatException(I18n.Diagnostic("Unknown SABnzbd handover.", "5f97cd4e64b5"));
                if (receipt.Job.Bridge is not null) return selectedId is null ? new(receipt.Job, true) :
                    throw new FormatException(I18n.Diagnostic("Managed VPN orders are automatically assigned.", "291b1d85b5af"));
                if (selectedId is not null && (receipt.Job.Phase == "rejected" ||
                    receipt.Job.ExternalId is { } known && known != selectedId))
                    throw new FormatException(I18n.Diagnostic("No other SABnzbd order number can be linked for this transfer.", "f1ebc1ac2e66"));
                externalId = receipt.Job.ExternalId ?? selectedId;
                if (externalId is null)
                    return new(receipt.Job, false, receipt.Job.Phase == "rejected" ? "SABnzbd has refused the NCB handover." :
                        "SABnzbd has not confirmed an order number. Select the appropriate identifier in the SABnzbd history.");
                if (selectedId is not null && SabIdAlreadyAssigned(receipt, selectedId))
                    throw new FormatException(I18n.Diagnostic("This SABnzbd order number already belongs to another handover.", "89d8d8803e2c"));
                service = state.Services.FirstOrDefault(item => item.Kind == "sabnzbd" && item.Url == receipt.Endpoint &&
                    item.Name.Equals(receipt.Job.Client, StringComparison.OrdinalIgnoreCase))
                    ?? throw new IOException(I18n.Diagnostic("The SABnzbd service that was originally used is no longer set up.", "b1a20daf25c2"));
            }

            var (lookup, route) = await ThroughService(Services.Url(receipt.Endpoint), async (http, observed, ct) =>
                ((await Services.ReadSabNzbStates(service, http, [externalId], ct)).GetValueOrDefault(externalId), observed),
                token, timeLimit: TimeSpan.FromSeconds(15));
            var status = lookup?.State;
            string missing = lookup?.Error ?? "SABnzbd does not report the order number in the queue or in the course.";
            var candidate = selectedId is null ? null : DescribeSabNzbLink(receipt, externalId, status, route, missing);
            if (previewOnly) return new(receipt.Job, status is not null, status is null ? missing : null, candidate);
            if (expectedRevision is not null && !expectedRevision.Equals(candidate?.Revision, StringComparison.OrdinalIgnoreCase))
                return new(receipt.Job, false, "The selected SABnzbd job has changed since the preview.", Conflict: true);
            token.ThrowIfCancellationRequested();
            lock (gate)
            {
                RequireCurrentNzbService(service, token);
                var sync = ApplySabNzbObservation(receipt.Job, externalId, lookup, route);
                SaveNzbHandoff(state.SabNzbHandoffs, receipt with { Job = sync.Job }, item => item.Job.TrackingId);
                return status is null ? sync with { Note = missing } : sync;
            }
        }
        finally { sabNzbSync.Release(); }
    }

    private bool SabIdAlreadyAssigned(SabNzbHandoff receipt, string externalId) =>
        state.SabNzbHandoffs.Any(other => other.Endpoint == receipt.Endpoint &&
            other.Job.TrackingId != receipt.Job.TrackingId && other.Job.ExternalId == externalId);

    private SabNzbLinkPreview DescribeSabNzbLink(SabNzbHandoff receipt, string id, Services.SabNzbState? status,
        string route, string missing)
    {
        var job = receipt.Job;
        string? revision = status is null ? null : SabNzbLinkRevision(receipt, id, status, route);
        return new(job.TrackingId, id, job.Client, job.FileName, job.SubmittedAt, status?.Name, status?.AddedAt, status?.Phase,
            status?.Category, route, NzbHandoffRouteName(route), revision, status is null ? missing : null);
    }

    internal static string SabNzbLinkRevision(SabNzbHandoff receipt, string id, Services.SabNzbState status, string route) =>
        Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
        {
            receipt.Endpoint, receipt.Job.TrackingId, receipt.Job.FileName, receipt.Job.SubmittedAt,
            ExternalId = id, status.Name, status.AddedAt, Route = route
        })));

    private async Task<SabNzbSubmission> SendTrackedSabNzb(Service service, byte[] data, string file, string? searchSource,
        CancellationToken token, NzbRequestIdentity? identity = null, HeldIndexerNzb? reviewed = null, NzbMetadataAcquisition? metadata = null)
    {
        if (string.IsNullOrWhiteSpace(service.Secret)) throw new FormatException(I18n.Diagnostic("For SABnzbd, an API key is required.", "af9c0c58941d"));
        await sabNzbSync.WaitAsync(token);
        try
        {
            return await ThroughService(Services.Url(service.Url), async (http, route, ct) =>
            {
                ct.ThrowIfCancellationRequested();
                var job = new SabNzbJob(Guid.NewGuid().ToString("N"), service.Name, file, DateTimeOffset.UtcNow,
                    HandoffRouteId: route, HandoffRouteName: NzbHandoffRouteName(route))
                { SearchSource = searchSource, NzbMetadata = reviewed is null ? metadata : reviewed.Metadata with { ReusedReview = true } };
                var receipt = new SabNzbHandoff(service.Url, job, identity);
                lock (gate)
                {
                    RequireCurrentNzbService(service, ct);
                    if (reviewed is not null) RequireHeldIndexerNzb(reviewed);
                    SaveNzbHandoff(state.SabNzbHandoffs, receipt, item => item.Job.TrackingId);
                }
                string id;
                try { id = await Services.SubmitSabNzb(service, http, data, file, ct); }
                catch (Services.SabNzbRejectedException)
                {
                    SaveNzbHandoff(state.SabNzbHandoffs, receipt with { Job = job with { Phase = "rejected" } }, item => item.Job.TrackingId);
                    throw;
                }
                catch (Exception error) when (!token.IsCancellationRequested && !lifetime.IsCancellationRequested &&
                    (ProbeError(error) || error is System.Text.Json.JsonException))
                {
                    throw new IOException(I18n.Diagnostic("SABnzbd did not confirm the handover. Check the entry in NZB client history.", "f8089aa0dbcf"), error);
                }
                lock (gate)
                {
                    if (SabIdAlreadyAssigned(receipt, id))
                    {
                        var check = new ExternalNzbCheck("correlation-error", DateTimeOffset.UtcNow, route, job.HandoffRouteName)
                        { ObservedExternalId = id };
                        SaveNzbHandoff(state.SabNzbHandoffs, receipt with
                        { Job = job with { LastCheck = check, Checks = [check] } }, item => item.Job.TrackingId);
                        throw new IOException(I18n.Diagnostic("SABnzbd reports an order number that already belongs to another handover.", "d6665a8f3395"));
                    }
                    SaveNzbHandoff(state.SabNzbHandoffs, receipt with { Job = job with { ExternalId = id, Phase = "submitted" } },
                        item => item.Job.TrackingId);
                }
                return new SabNzbSubmission(service.Name, [id], job.TrackingId)
                {
                    HandoffRouteId = job.HandoffRouteId, HandoffRouteName = job.HandoffRouteName
                };
            }, token);
        }
        finally { sabNzbSync.Release(); }
    }
}
