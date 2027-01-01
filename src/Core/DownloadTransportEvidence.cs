using System.Text.Json;

namespace MultiTunnelDL.Core;

public sealed record DownloadTransportHop(string Role, string? ProfileId, string Label, string Kind, string? WindowsAdapterId = null);
public sealed record DownloadTransportPathChange(string Code, int? ConfiguredIndex, int? OpenedIndex);
public sealed record DownloadTransportExit(string Address, DateTimeOffset CheckedAt, bool Reused = false);
public sealed record DownloadSecondaryTransport(string RouteId, string Outcome, DateTimeOffset RequestedAt,
    DateTimeOffset? ReadyAt, DateTimeOffset? DecidedAt, DownloadTransportHop[] OpenedPath)
{
    public DownloadTransportExit? Exit { get; init; }
    public string? SelectedRouteLabel { get; init; }
    public DownloadTransportHop[] ConfiguredPath { get; init; } = [];
    public string PathStatus => DownloadTransportRun.ComparePath(ConfiguredPath, OpenedPath);
    public DownloadTransportPathChange[] PathChanges => DownloadTransportRun.DescribePathChanges(ConfiguredPath, OpenedPath);
}
public sealed record DownloadTransportRun(string SelectedRouteId, DateTimeOffset StartedAt, DateTimeOffset? TransportReadyAt,
    DateTimeOffset? TransferStartedAt, DateTimeOffset? FinishedAt, string Status, string? FailureCode, DownloadTransportHop[] OpenedPath)
{
    public string? Id { get; init; }
    public string? SelectedRouteLabel { get; init; }
    public DownloadTransportHop[] ConfiguredPath { get; init; } = [];
    public DownloadSecondaryTransport? Secondary { get; init; }
    public DownloadTransportExit? Exit { get; init; }
    public string PathStatus => Status.StartsWith("local-", StringComparison.Ordinal) ? "local-only" : ComparePath(ConfiguredPath, OpenedPath);

    public DownloadTransportPathChange[] PathChanges => Status.StartsWith("local-", StringComparison.Ordinal) ? [] :
        DescribePathChanges(ConfiguredPath, OpenedPath);

    internal static DownloadTransportPathChange[] DescribePathChanges(DownloadTransportHop[] configured, DownloadTransportHop[] opened)
    {
        if (configured.Length == 0 || opened.Length == 0) return [];
        var lengths = new int[configured.Length + 1, opened.Length + 1];
        for (int expected = configured.Length - 1; expected >= 0; expected--)
            for (int actual = opened.Length - 1; actual >= 0; actual--)
                lengths[expected, actual] = SameHop(configured[expected], opened[actual]) ? 1 + lengths[expected + 1, actual + 1] :
                    Math.Max(lengths[expected + 1, actual], lengths[expected, actual + 1]);

        var unmatchedPlan = new List<int>();
        var unmatchedOpened = new List<int>();
        int left = 0, right = 0;
        while (left < configured.Length && right < opened.Length)
        {
            if (SameHop(configured[left], opened[right])) { left++; right++; }
            else if (lengths[left + 1, right] >= lengths[left, right + 1]) unmatchedPlan.Add(left++);
            else unmatchedOpened.Add(right++);
        }
        while (left < configured.Length) unmatchedPlan.Add(left++);
        while (right < opened.Length) unmatchedOpened.Add(right++);

        var changes = new List<DownloadTransportPathChange>();
        foreach (int planned in unmatchedPlan)
        {
            var hop = configured[planned];
            int match = unmatchedOpened.FindIndex(actual => SameHop(hop, opened[actual]));
            string code = "order-changed";
            if (match < 0)
            {
                match = unmatchedOpened.FindIndex(actual => hop.ProfileId == opened[actual].ProfileId && hop.Kind == opened[actual].Kind);
                code = match < 0 ? "not-observed" : opened[unmatchedOpened[match]].WindowsAdapterId is null ? "adapter-unobserved" : "adapter-changed";
            }
            changes.Add(new(code, planned, match < 0 ? null : unmatchedOpened[match]));
            if (match >= 0) unmatchedOpened.RemoveAt(match);
        }
        changes.AddRange(unmatchedOpened.Select(actual => new DownloadTransportPathChange("additional-hop", null, actual)));
        return [.. changes];
    }

    internal static string ComparePath(DownloadTransportHop[] configured, DownloadTransportHop[] opened)
    {
        if (opened.Length == 0) return "unobserved";
        if (configured.Length == 0) return "missing-plan";
        int next = 0;
        foreach (var actual in opened)
            if (next < configured.Length && SameHop(configured[next], actual)) next++;
        if (next != configured.Length) return "different";
        return opened.Length == configured.Length ? "matching" : "additional-hops";
    }

    private static bool SameHop(DownloadTransportHop expected, DownloadTransportHop actual) =>
        expected.ProfileId == actual.ProfileId && expected.Kind == actual.Kind &&
        (expected.WindowsAdapterId is null || string.Equals(expected.WindowsAdapterId, actual.WindowsAdapterId, StringComparison.OrdinalIgnoreCase));
}

internal sealed partial class Transport
{
    internal DownloadTransportHop[] OpenedPath { get; private set; } = [];

    internal Transport WithOpenedPath(string role, Profile? profile = null, Transport? parent = null,
        string? underlayAdapter = null, bool recoveryByeDpi = false)
    {
        var basis = parent?.OpenedPath ?? [];
        if (underlayAdapter is not null)
            basis = [.. basis, new("underlay", null, "Connected Windows adapter", "windows-adapter", underlayAdapter)];
        if (recoveryByeDpi) basis = [.. basis, new("underlay", null, "ByeDPI", "local-bye-dpi")];
        if (profile?.Type == ChainProfileType)
        {
            try
            {
                OpenedPath = [.. basis, .. ReadChain(profile).Select(hop => new DownloadTransportHop(role, hop.Id, hop.Name, hop.Type))];
                return this;
            }
            catch (Exception error) when (error is FormatException or JsonException or InvalidOperationException)
            { role = "chain-details-unavailable"; }
        }
        if (role == "linux-http")
        {
            OpenedPath = [new(role, null, "Linux · Direct", "linux-http")];
            return this;
        }
        var type = profile?.Type ?? (WindowsVpnAdapterId is null ? "local-http" : "windows-adapter");
        var name = profile?.Name ?? (WindowsVpnAdapterId is null ? "Local HTTP connection" : "Connected Windows adapter");
        OpenedPath = [.. basis, new(role, profile?.Id, name, type, WindowsVpnAdapterId)];
        return this;
    }
}

public sealed partial class Engine
{
    private const int DownloadTransportHistoryLimit = 8;

    private Profile? ConfiguredProxyRelay(Profile? selected) => state.Profiles.FirstOrDefault(item =>
        !IsApplicationProfile(item) && item.Id == state.Settings.RelayProfile && item.Enabled &&
        item.Id != selected?.Id && item.Type is not ("socks4" or "socks4a" or "tor"));

    private DownloadTransportHop[] CaptureDownloadPath(Profile? profile, string transportKey)
    {
        if (profile is null && transportKey.StartsWith("linux-http:", StringComparison.Ordinal))
            return [new("configured", null, "Linux · Direct", "linux-http")];
        if (profile is null) return transportKey.StartsWith("windows:", StringComparison.Ordinal)
            ? [new("configured", null, "Connected Windows adapter", "windows-adapter", transportKey["windows:".Length..])]
            : [new("configured", null, "Local HTTP connection", "local-http")];

        var path = ConfiguredDownloadPath(profile);
        if (profile.Id == NativeWindowsRoute)
            return path.Select(hop => hop with { WindowsAdapterId = state.Settings.NativeWindowsDownloadAdapter }).ToArray();
        if (transportKey.StartsWith("ed2k-windows-vpn|", StringComparison.Ordinal))
            return path.Select(hop => hop with { WindowsAdapterId = transportKey["ed2k-windows-vpn|".Length..] }).ToArray();
        if (transportKey.StartsWith("app-relay:", StringComparison.Ordinal))
            return [.. ConfiguredDownloadPath(LauncherProfile(), "configured-app-relay"), .. path];
        if (transportKey.StartsWith("launcher:", StringComparison.Ordinal) && RecoveredAdapter() is { } recovered)
            return [new("configured-underlay", null, "Connected Windows adapter", "windows-adapter", recovered), .. path];
        if (profile.Id is I2pRoute or I2pTorrentRoute || transportKey.StartsWith("launcher:", StringComparison.Ordinal)) return path;
        try
        {
            if (Transport.NeedsRelay(profile, state.Settings.EndpointAddresses) && ConfiguredProxyRelay(profile) is { } relay)
                return [.. ConfiguredDownloadPath(relay, "configured-proxy-relay"), .. path];
        }
        catch (Exception error) when (error is FormatException or IOException or InvalidOperationException) { }
        return path;
    }

    private static DownloadTransportHop[] ConfiguredDownloadPath(Profile? profile, string role = "configured")
    {
        if (profile is null) return [];
        if (profile.Type == Transport.ChainProfileType)
        {
            try { return Transport.ReadChain(profile).Select(hop => new DownloadTransportHop(role, hop.Id, hop.Name, hop.Type)).ToArray(); }
            catch (Exception error) when (error is FormatException or JsonException or InvalidOperationException) { }
        }
        return [new(role, profile.Id, profile.Name, profile.Type)];
    }

    public DownloadTransportRun DownloadTransportReceipt(string taskId, string runId)
    {
        lock (gate) return FindDownloadTransportReceipt(state, taskId, runId, running.GetValueOrDefault(taskId));
    }

    internal static DownloadTransportRun SavedDownloadTransportReceipt(string taskId, string runId) =>
        FindDownloadTransportReceipt(Storage.Read(), taskId, runId, null);

    private static DownloadTransportRun FindDownloadTransportReceipt(State snapshot, string taskId, string runId, Transfer? active)
    {
        if (!Guid.TryParseExact(runId, "N", out var key)) throw new FormatException(I18n.Diagnostic("Enter the transport test identifier.", "a0aac9b6fa96"));
        var job = snapshot.Jobs.Find(item => item.Id == taskId) ?? throw new FileNotFoundException(I18n.Diagnostic("The download order was not found.", "d36f20ee077f"));
        string id = key.ToString("N");
        if (active?.TransportRunId == id) return ObserveDownloadTransport(active, "running", null, null);
        return DescribeDownloadTransports(job, null).FirstOrDefault(run => run.Id == id) ??
            throw new FileNotFoundException(I18n.Diagnostic("The transport attempt is not stored for this order.", "fb7e76fc7e8d"));
    }

    private static DownloadTransportRun ObserveDownloadTransport(Transfer transfer, string status, DateTimeOffset? finishedAt, string? failure) =>
        new(transfer.ProfileId, transfer.StartedAt, transfer.TransportReadyAt, transfer.ContentTransferStartedAt, finishedAt,
            transfer.CompletedLocally ? "local-" + status : status, failure, [.. transfer.OpenedPath])
                {
            Id = transfer.TransportRunId, SelectedRouteLabel = transfer.SelectedRouteLabel, ConfiguredPath = [.. transfer.ConfiguredPath],
            Secondary = CopySecondaryTransport(transfer.SecondaryTransport), Exit = transfer.ExitObservation
        };

    private static DownloadSecondaryTransport? CopySecondaryTransport(DownloadSecondaryTransport? secondary) =>
        secondary is null ? null : secondary with { OpenedPath = [.. secondary.OpenedPath], ConfiguredPath = [.. secondary.ConfiguredPath] };

    private static DownloadTransportRun[] DescribeDownloadTransports(DownloadItem job, Transfer? active)
    {
        var history = (job.DownloadTransportRuns ?? []).TakeLast(DownloadTransportHistoryLimit).Select(run =>
            run with { OpenedPath = [.. run.OpenedPath], ConfiguredPath = [.. run.ConfiguredPath], Secondary = CopySecondaryTransport(run.Secondary) }).ToArray();
        return active is null ? history : [.. history.TakeLast(DownloadTransportHistoryLimit - 1),
            ObserveDownloadTransport(active, "running", null, null)];
    }

    private static void RetainDownloadTransport(DownloadItem job, Transfer transfer, string? failure)
    {
        job.DownloadTransportRuns = [.. (job.DownloadTransportRuns ?? []).TakeLast(DownloadTransportHistoryLimit - 1),
            ObserveDownloadTransport(transfer, TaskStatus(job), DateTimeOffset.UtcNow, failure)];
    }
}
