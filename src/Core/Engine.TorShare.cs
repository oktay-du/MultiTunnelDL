using System.Security.Cryptography;

namespace MultiTunnelDL.Core;

public sealed record TorShareReceipt(string Id, string JobId, string FileName, long Size, string? RouteId, DateTimeOffset StartedAt,
    DateTimeOffset? PublishedAt, DateTimeOffset? ExpiresAt, DateTimeOffset FinishedAt, string Outcome, string EndReason,
    int Downloads, int CompletedRanges, long SentBytes)
{
    public long? CompletedPayloadBytes { get; init; }
    public long? InterruptedPayloadBytes { get; init; }
    public int? InterruptedTransfers { get; init; }
    public string? UpstreamRouteLabel { get; init; }
    public string? ObservedUnderlay { get; init; }
    public TorShareCoverage? Coverage { get; init; }
}
public sealed record TorShareHistory(TorShareReceipt[] Items, bool HistoryWriteFailed);

public sealed partial class Engine
{
    private TorShareSession? managedTorShare;
    private bool torShareHistoryWriteFailed;

    public TorShareHistory TorShareHistory(string? jobId = null)
    {
        lock (gate) return ReadTorShareHistory(state, jobId, torShareHistoryWriteFailed);
    }

    internal static TorShareHistory SavedTorShareHistory(string? jobId = null) => ReadTorShareHistory(Storage.Read(), jobId, false);

    public TorShareReceipt TorShareReceiptById(string id)
    {
        lock (gate) return FindTorShareReceipt(state, id);
    }

    internal static TorShareReceipt SavedTorShareReceipt(string id) => FindTorShareReceipt(Storage.Read(), id);

    private static TorShareReceipt FindTorShareReceipt(State saved, string id)
    {
        if (!Guid.TryParseExact(id, "N", out var parsed)) throw new FormatException(I18n.Diagnostic("Provide a running identifier from the gate release profile.", "ab9c053335fa"));
        string normalized = parsed.ToString("N");
        return saved.TorShareHistory.FindLast(item => item.Id == normalized) ??
            throw new FileNotFoundException(I18n.Diagnostic("The Tor release document is not stored.", "6072a9a5e890"));
    }

    private static TorShareHistory ReadTorShareHistory(State state, string? jobId, bool failed) =>
        new(state.TorShareHistory.Where(item => jobId is null || item.JobId == jobId)
            .OrderByDescending(item => item.FinishedAt).ThenBy(item => item.Id, StringComparer.Ordinal).ToArray(), failed);

    internal void SaveTorShare(TorShareStatus completed, string? routeId)
    {
        var receipt = new TorShareReceipt(completed.RunId!, completed.JobId!, completed.FileName!, completed.Size!.Value,
            routeId, completed.StartedAt!.Value, completed.PublishedAt, completed.ExpiresAt, completed.FinishedAt!.Value, completed.State,
            completed.EndReason ?? completed.State, completed.Downloads, completed.CompletedRanges, completed.SentBytes)
        {
            CompletedPayloadBytes = completed.CompletedPayloadBytes, InterruptedPayloadBytes = completed.InterruptedPayloadBytes,
            InterruptedTransfers = completed.InterruptedTransfers, UpstreamRouteLabel = completed.UpstreamRouteLabel,
            ObservedUnderlay = completed.ObservedUnderlay, Coverage = completed.Coverage
        };
        lock (gate) torShareHistoryWriteFailed = !TrySaveBoundedHistory(state.TorShareHistory, receipt, 32,
            history => state.TorShareHistory = history);
    }

    public TorShareStatus TorShare()
    {
        lock (gate) return managedTorShare?.View() ?? new("idle");
    }

    public TorSharePreview PreviewTorShare(TorShareInput request)
    {
        lock (gate) return PreviewTorShare(state, request);
    }

    internal static TorSharePreview PreviewSavedTorShare(TorShareInput request) => PreviewTorShare(Storage.Read(), request);

    internal static TorSharePreview PreviewTorShare(State state, TorShareInput request)
    {
        var job = SelectedTorShareJob(state, request);
        var selected = TorSharePath(job.File, request.RelativeFile);
        using var file = LocalShareFiles.Open(selected, randomAccess: true);
        return DescribeTorShare(state, job, request, selected, file);
    }

    private static DownloadItem SelectedTorShareJob(State state, TorShareInput request)
    {
        if (request.Minutes is < 1 or > 1440) throw new FormatException(I18n.Diagnostic("The gate release time must be 1 to 1,440 minutes.", "cfe60c3ca36c"));
        if (request.ExpectedRevision is { } revision && (revision.Length != 64 || !revision.All(Uri.IsHexDigit)))
            throw new FormatException(I18n.Diagnostic("The Tor Release Revision shall consist of 64 hexadecimal characters.", "ffcc02f608d3"));
        return state.Jobs.Find(item => item.Id == request.JobId && item.Status == "Finished") ??
            throw new FormatException(I18n.Diagnostic("Select a completed download for Tor sharing.", "122967a50546"));
    }

    private static TorSharePreview DescribeTorShare(State state, DownloadItem job, TorShareInput request, string selected, FileStream file)
    {
        var properties = new FileInfo(selected);
        long size = file.Length;
        var modified = properties.LastWriteTimeUtc;
        string? relative = Directory.Exists(job.File) ? Path.GetRelativePath(job.File, selected) : null;
        string route = state.Tor.UpstreamRoute;
        var profile = state.Profiles.Find(item => item.Id == route);
        var identity = new
        {
            job.Id, selected, size, modified, properties.CreationTimeUtc, request.Minutes, sample = LocalShareFiles.SampleSha256(file),
            route, profileData = profile?.Data, profileType = profile?.Type,
            proxyPassword = profile?.LocalProxyPassword, underlayOverride = profile?.JuicityUnderlayOverride
        };
        string revision = Convert.ToHexStringLower(SHA256.HashData(System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(identity, Storage.Json)));
        if (request.ExpectedRevision is { } expected && !revision.Equals(expected, StringComparison.OrdinalIgnoreCase))
            throw new TorSharePreviewChangedException();
        return new(job.Id, Path.GetFileName(selected), relative, size, modified, request.Minutes, revision)
        { UpstreamRouteId = route.Length == 0 ? null : route, UpstreamRouteLabel = route.Length == 0 ? "Protected Windows VPN" : profile?.Name ?? route };
    }

    public TorShareStatus StartTorShare(TorShareInput request)
    {
        lock (gate)
        {
            if (lifetime.IsCancellationRequested) throw new IOException(I18n.Diagnostic("MultiTunnelDL is just ending.", "f5934f820ae2"));
            if (managedTorShare is { Work.IsCompleted: false }) throw new IOException(I18n.Diagnostic("There is already a gate release.", "13a224b7b00c"));
            var job = SelectedTorShareJob(state, request);
            string path = TorSharePath(job.File, request.RelativeFile);
            var opened = LocalShareFiles.Open(path, randomAccess: true);
            try
            {
                var preview = DescribeTorShare(state, job, request, path, opened);
                if (ownedTor is not { HasExited: false } process || Volatile.Read(ref torBootstrap) != 100)
                    throw new IOException(I18n.Diagnostic("The gate managed by MultiTunnelDL must be ready with a protected access.", "fc80d89fe8dd"));
                var underlay = state.Tor.UpstreamRoute;
                var upstreamGateway = torUpstream;
                var parentData = underlay.Length == 0 ? null : TorVpnProfile(underlay).Data;
                string? initialRoute = ShareProtection();
                if (initialRoute is null) throw new IOException(I18n.Diagnostic("The protected route of the managed Tor process is not available.", "342e620a7387"));
                var share = new TorShareSession(preview, opened, lifetime.Token,
                    initialRoute.StartsWith("windows|", StringComparison.Ordinal) ? "windows-vpn" : "app-vpn");
                share.Start(PortableTor.ControlEndpoint, PortableTor.ControlCookie, ProtectedRoute,
                    completed => SaveTorShare(completed, underlay.Length == 0 ? null : underlay));
                managedTorShare = share;
                return share.View();

                bool ProtectedRoute() => string.Equals(initialRoute, ShareProtection(), StringComparison.Ordinal);

                string? ShareProtection()
                {
                    lock (gate)
                    {
                        if (!ReferenceEquals(ownedTor, process) || process.HasExited || state.Tor.UpstreamRoute != underlay ||
                            Volatile.Read(ref torBootstrap) != 100 || lifetime.IsCancellationRequested) return null;
                        var host = ReadHostNetwork();
                        string? adapter = AppTunnelHostReady(host) ? host!.AdapterId : null;
                        if (underlay.Length == 0) return adapter is null ? null : "windows|" + adapter;
                        if (upstreamGateway is null || !ReferenceEquals(upstreamGateway, torUpstream)) return null;
                        try
                        {
                            var profile = TorVpnProfile(underlay);
                            if (!string.Equals(profile.Data, parentData, StringComparison.Ordinal)) return null;
                            var transport = TransportKey(profile, CoreFor(profile));
                            if (adapter is not null) return "windows|" + adapter + "|" + transport;
                            return IsAppVpnRelayRoute(profile) ? "app|" + transport : null;
                        }
                        catch (IOException) { return null; }
                    }
                }
            }
            catch
            {
                opened.Dispose();
                throw;
            }
        }
    }

    public static string TorSharePath(string output, string? relative)
    {
        string root = LocalShareFiles.ValidatePath(output);
        if (!Directory.Exists(root))
        {
            if (!string.IsNullOrWhiteSpace(relative)) throw new FormatException(I18n.Diagnostic("The order already contains a single file.", "ea51a4a8f53f"));
            return root;
        }
        var parts = relative?.Replace('\\', '/').Split('/');
        if (parts is null or { Length: < 1 or > 64 } || parts.Any(part => part.Length == 0 || part.Trim() != part ||
            part is "." or ".." || part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0))
            throw new FormatException(I18n.Diagnostic("Select a single file from the finished download folder.", "ed1d51ed45b1"));
        var file = LocalShareFiles.ValidatePath(Path.Combine(root, Path.Combine(parts)));
        string prefix = Path.TrimEndingDirectorySeparator(root) + Path.DirectorySeparatorChar;
        if (!file.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) || Directory.Exists(file))
            throw new FormatException(I18n.Diagnostic("The Tor share requires exactly one file from the selected order.", "97f6b36524a0"));
        return file;
    }

    public async Task<TorShareStatus> StopTorShare(CancellationToken token)
    {
        TorShareSession? share;
        lock (gate)
        {
            share = managedTorShare;
            share?.Stop();
        }
        if (share is null) return new("idle");
        await share.Work.WaitAsync(token);
        return share.View();
    }

    private Task FinishTorShare()
    {
        lock (gate) return managedTorShare?.Work ?? Task.CompletedTask;
    }
}
