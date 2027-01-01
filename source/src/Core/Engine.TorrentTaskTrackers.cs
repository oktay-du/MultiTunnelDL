using System.Security.Cryptography;
using System.Text.Json;

namespace MultiTunnelDL.Core;

public sealed record TorrentTaskTrackers(string[] Addresses, bool Custom, bool OnActiveRoute)
{
    public string? Revision { get; init; }
}
public sealed record TorrentTrackerLabel(int Position, string Server, bool AddressDetailsHidden);
public sealed record TorrentTrackerReviewInput(string[]? Addresses, bool Restore = false, string? ExpectedRevision = null);
public sealed record TorrentTrackerReview(string TaskId, string CurrentRevision, string? ReviewRevision, bool Custom, bool OnActiveRoute,
    bool TrackersAllowed, TorrentTrackerLabel[] Current, TorrentTrackerLabel[]? Proposed = null, bool? WillRestore = null);
public sealed class TorrentTrackerRevisionException(string currentRevision)
    : IOException(I18n.Diagnostic("The tracker list or proposed change is different from the preview.", "ec55acd2157b"))
{
    public string CurrentRevision { get; } = currentRevision;
}

public sealed partial class Engine
{
    public async Task<TorrentSwarmCounts> ScrapeTaskTracker(string id, string address, CancellationToken token)
    {
        var tracker = Torrent.EditableTracker(address) ?? throw new FormatException(I18n.Diagnostic("Select a tracker from the job.", "2b2a61298abd"));
        Torrent.TrackerContext? active;
        DownloadItem job;
        Lease? lease = null;
        string? key = null;
        bool udp;
        lock (gate)
        {
            if (!TunnelUnderlayReady())
                throw new IOException(I18n.Diagnostic("The statistics query requires the protected Windows VPN path.", "5d97dc406cc5"));
            job = TorrentTask(id);
            var transfer = running.GetValueOrDefault(id);
            active = transfer?.TorrentTrackers.Current;
            if (!TrackerAddresses(job, active).Contains(tracker.AbsoluteUri, StringComparer.Ordinal))
                throw new FormatException(I18n.Diagnostic("The tracker is not assigned to the torrent.", "8b23551f0074"));
            udp = state.Settings.TorrentUdpTrackers;
            var profile = DownloadCandidates().OfType<Profile>()
                .FirstOrDefault(item => item.Id == (transfer?.ProfileId ?? job.RequiredRoute ?? job.LastRouteId) && IsGopeedRoute(item));
            if (profile is null || !TorrentLayersAllowed(state.Settings, profile))
                throw new IOException(I18n.Diagnostic("First, select an available app route for the torrent.", "c84fe8959cff"));
            if (active is null)
            {
                var core = CoreFor(profile);
                key = TransportKey(profile, core);
                lease = Borrow(key, profile, core);
            }
        }
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token, lifetime.Token, active?.Lifetime ?? CancellationToken.None);
        timeout.CancelAfter(TimeSpan.FromSeconds(35));
        try
        {
            if (active is null)
            {
                var transport = await lease!.Transport.WaitAsync(timeout.Token);
                active = await Torrent.ReadTrackerContext(transport, job.Url, TorrentBytes(job), timeout.Token);
            }
            return await Torrent.ScrapeTracker(active.Transport, tracker, active.Hash, udp, timeout.Token);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        { throw new IOException(I18n.Diagnostic("Statistics query ended with time limit or route change.", "ab92e3607128")); }
        finally { if (lease is not null) Return(key!, lease); }
    }

    public TorrentTrackerActivity TaskTrackerActivity(string id)
    {
        lock (gate)
        {
            _ = TorrentTask(id);
            return running.GetValueOrDefault(id)?.TorrentTrackers.Activity() ?? new(0, 0, 0);
        }
    }

    public TorrentTaskTrackers TaskTrackers(string id)
    {
        lock (gate) return DescribeTaskTrackers(TorrentTask(id), running.GetValueOrDefault(id)?.TorrentTrackers.Current);
    }

    public TorrentTaskTrackers SetTaskTrackers(string id, string[]? addresses, string? expectedCurrentRevision = null)
    {
        var validated = ValidateTaskTrackerAddresses(addresses);
        lock (gate)
        {
            var job = TorrentTask(id);
            var active = running.GetValueOrDefault(id)?.TorrentTrackers.Current;
            var current = DescribeTaskTrackers(job, active);
            if (expectedCurrentRevision is not null && !string.Equals(current.Revision, expectedCurrentRevision, StringComparison.OrdinalIgnoreCase))
                throw new TorrentTrackerRevisionException(current.Revision!);
            SaveTaskTrackers(job, validated);
            return DescribeTaskTrackers(job, active);
        }
    }

    public TorrentTrackerReview ReviewTaskTrackers(string id, TorrentTrackerReviewInput? change = null, bool apply = false)
    {
        lock (gate)
        {
            var job = TorrentTask(id);
            var active = running.GetValueOrDefault(id)?.TorrentTrackers.Current;
            var current = DescribeTaskTrackers(job, active);
            bool allowed = job.TorrentPeerSources?.Trackers != false;
            if (change is null) return TrackerReview(job.Id, current, allowed);
            if (change.Restore == (change.Addresses is not null))
                throw new FormatException(I18n.Diagnostic("Select tracker addresses or the original trackers for preview.", "2351f967b53d"));
            var replacement = ValidateTaskTrackerAddresses(change.Addresses);
            if (!allowed && replacement is { Length: > 0 })
                throw new FormatException(I18n.Diagnostic("Trackers are disabled for this imported torrent.", "117190b438c4"));
            var planned = replacement ?? (allowed ? OriginalTaskTrackerAddresses(job, active) : []);
            var review = TrackerReview(job.Id, current, allowed) with
            {
                ReviewRevision = TrackerRevision(new { current.Revision, change.Restore, planned }),
                Proposed = RedactedTrackers(planned), WillRestore = change.Restore
            };
            if (!apply) return review;
            if (change.ExpectedRevision is not { Length: 64 } expected || !expected.All(Uri.IsHexDigit))
                throw new FormatException(I18n.Diagnostic("Specify the SHA-256 version of the tracker preview.", "7528c02e068f"));
            if (!string.Equals(review.ReviewRevision, expected, StringComparison.OrdinalIgnoreCase))
                throw new TorrentTrackerRevisionException(review.CurrentRevision);
            SaveTaskTrackers(job, replacement);
            return TrackerReview(job.Id, DescribeTaskTrackers(job, active), allowed);
        }
    }

    internal static async Task<TorrentTrackerReview> ReviewSavedTaskTrackers(string id, TorrentTrackerReviewInput? change, bool apply)
    {
        await using var engine = new Engine(Storage.Read());
        return engine.ReviewTaskTrackers(id, change, apply);
    }

    private void SaveTaskTrackers(DownloadItem job, string[]? validated)
    {
        if (validated is { Length: > 0 } && job.TorrentPeerSources?.Trackers == false)
            throw new FormatException(I18n.Diagnostic("Trackers are disabled for this imported torrent.", "117190b438c4"));
        var old = job.TrackerOverride;
        if ((old is null) == (validated is null) && (old ?? []).SequenceEqual(validated ?? [], StringComparer.Ordinal)) return;
        job.TrackerOverride = validated;
        try { Storage.Save(state); }
        catch { job.TrackerOverride = old; throw; }
    }

    private static string[]? ValidateTaskTrackerAddresses(string[]? addresses)
    {
        if (addresses is { Length: > 500 }) throw new FormatException(I18n.Diagnostic("Up to 500 trackers per order are possible.", "3ed5b1cd91b9"));
        return addresses?.Select(address =>
        {
            if (string.IsNullOrWhiteSpace(address) || address.Length > 2048)
                throw new FormatException(I18n.Diagnostic("Enter a valid HTTP, HTTPS or UDP tracker address.", "410ac1894d17"));
            var uri = Torrent.EditableTracker(address.Trim());
            if (uri is null || uri.UserInfo.Length != 0 || uri.Fragment.Length != 0)
                throw new FormatException(I18n.Diagnostic("Enter a valid HTTP, HTTPS or UDP tracker address.", "410ac1894d17"));
            return uri.AbsoluteUri;
        }).Distinct(StringComparer.Ordinal).ToArray();
    }

    private static TorrentTaskTrackers DescribeTaskTrackers(DownloadItem job, Torrent.TrackerContext? active)
    {
        var current = TrackerAddresses(job, active).ToArray();
        bool custom = job.TrackerOverride is not null;
        return new(current, custom, active is not null)
        { Revision = TrackerRevision(new { job.Id, custom, current, allowed = job.TorrentPeerSources?.Trackers != false }) };
    }

    private static TorrentTrackerReview TrackerReview(string id, TorrentTaskTrackers current, bool allowed) =>
        new(id, current.Revision!, null, current.Custom, current.OnActiveRoute, allowed, RedactedTrackers(current.Addresses));

    private static TorrentTrackerLabel[] RedactedTrackers(string[] addresses) => addresses.Select((address, index) =>
        Uri.TryCreate(address, UriKind.Absolute, out var tracker)
            ? new TorrentTrackerLabel(index + 1, Torrent.SourceLabel(tracker), tracker.AbsolutePath != "/" || tracker.Query.Length > 0)
            : new TorrentTrackerLabel(index + 1, "Unknown", true)).ToArray();

    private static string TrackerRevision<T>(T value) =>
        Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(value, Storage.Json)));

    public async Task<TorrentAnnounceResult> ReannounceTaskTracker(string id, string address, CancellationToken token)
    {
        var tracker = Torrent.EditableTracker(address) ?? throw new FormatException(I18n.Diagnostic("Select a tracker from the job.", "2b2a61298abd"));
        Lease? lease = null;
        string? key = null;
        Torrent.TrackerSession? session;
        Torrent.TrackerContext? active;
        DownloadItem job;
        bool udp;
        long bytes;
        lock (gate)
        {
            job = TorrentTask(id);
            var transfer = running.GetValueOrDefault(id);
            session = transfer?.TorrentTrackers;
            active = session?.Current;
            if (!TrackerAddresses(job, active).Contains(tracker.AbsoluteUri, StringComparer.Ordinal))
                throw new FormatException(I18n.Diagnostic("The tracker is no longer assigned to the job.", "07b9cfc59569"));
            udp = state.Settings.TorrentUdpTrackers;
            bytes = job.Bytes;
            if (active is null)
            {
                if (transfer is not null) throw new IOException(I18n.Diagnostic("The active torrent connection is waiting for metadata.", "083698d7ac48"));
                var route = job.RequiredRoute ?? job.LastRouteId;
                var profile = DownloadCandidates().OfType<Profile>().FirstOrDefault(item => item.Id == route);
                if (profile is null || !TorrentLayersAllowed(state.Settings, profile) || !TunnelUnderlayReady())
                    throw new IOException(I18n.Diagnostic("For new registration, first choose an available protected route for this torrent.", "4bef57ce79aa"));
                var core = CoreFor(profile);
                key = TransportKey(profile, core);
                lease = Borrow(key, profile, core);
            }
        }
        if (active is not null)
            return await Torrent.Reannounce(active, tracker, bytes, udp, token, session!.NewPeers);
        try
        {
            using var time = CancellationTokenSource.CreateLinkedTokenSource(token, lifetime.Token);
            time.CancelAfter(TimeSpan.FromSeconds(45));
            var transport = await lease!.Transport.WaitAsync(time.Token);
            var context = await Torrent.ReadTrackerContext(transport, job.Url, TorrentBytes(job), time.Token);
            if (job.ObservedTrackers is null && context.Original.Length > 0)
            {
                lock (gate)
                {
                    if (state.Jobs.Contains(job))
                    {
                        var old = job.ObservedTrackers;
                        job.ObservedTrackers = context.Original.Select(uri => uri.AbsoluteUri).ToArray();
                        try { Storage.Save(state); }
                        catch { job.ObservedTrackers = old; throw; }
                    }
                }
            }
            return await Torrent.Reannounce(context, tracker, bytes, udp, time.Token);
        }
        finally { Return(key!, lease!); }
    }

    private DownloadItem TorrentTask(string id) => state.Jobs.Find(job => job.Id == id && job.Kind == "torrent")
        ?? throw new FormatException(I18n.Diagnostic("Torrent order is missing.", "0105ecda2210"));

    private static byte[]? TorrentBytes(DownloadItem job) => job.TorrentData is { } data ? Convert.FromBase64String(data) : null;

    private static string[] TrackerAddresses(DownloadItem job, Torrent.TrackerContext? active) =>
        job.TorrentPeerSources?.Trackers == false ? [] : job.TrackerOverride ?? OriginalTaskTrackerAddresses(job, active);

    private static string[] OriginalTaskTrackerAddresses(DownloadItem job, Torrent.TrackerContext? active) =>
        active?.Original.Select(uri => uri.AbsoluteUri).ToArray() ?? job.ObservedTrackers ??
        Torrent.OriginalTrackers(job.Url, TorrentBytes(job)).Select(uri => uri.AbsoluteUri).ToArray();
}
