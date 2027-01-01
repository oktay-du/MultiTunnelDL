using System.Net;
using System.Text;

namespace MultiTunnelDL.Core;

public sealed record TorrentTrackerSourceView(string Id, string Address, string? RouteId, bool Automatic, int Count,
    DateTimeOffset? CheckedAt, DateTimeOffset? UpdatedAt, string? Problem);
public sealed record TorrentTrackerSource(string Id, string Address, string? RouteId, bool Automatic, string[] Trackers,
    DateTimeOffset? CheckedAt = null, DateTimeOffset? UpdatedAt = null, string? Problem = null);
public sealed record SavedTorrentTracker(string Address, string Source, DateTimeOffset FirstSeen, DateTimeOffset LastSeen);
public sealed record TorrentTrackerInspection(string Name, bool Private, string[] Trackers, int NewTrackers);

public sealed partial class Engine
{
    private Task? trackerRefresh;
    private readonly HashSet<string> refreshingTrackerSources = new(StringComparer.Ordinal);
    private static bool UnverifiedTrackerCandidate(SavedTorrentTracker tracker) =>
        tracker.Source.StartsWith("Magnetlink · ", StringComparison.Ordinal) ||
        tracker.Source.StartsWith("Tracker source · ", StringComparison.Ordinal);
    private static bool SwarmSpecificTracker(SavedTorrentTracker tracker) =>
        tracker.Source.StartsWith("RuTracker · ", StringComparison.Ordinal);
    internal static bool IsSupplementalTrackerFeed(string address) => address is
        "https://raw.githubusercontent.com/adysec/tracker/main/trackers_all.txt" or
        "https://raw.githubusercontent.com/Tunglies/TrackersList/main/all.txt";

    internal static void SeedTorrentTrackerSources(State state)
    {
        if (!state.TorrentTrackerDefaultsSeeded)
        {
            AddDefault("public-trackers", "https://raw.githubusercontent.com/ngosang/trackerslist/master/trackers_all.txt");
            AddDefault("public-tracker-ips", "https://raw.githubusercontent.com/ngosang/trackerslist/master/trackers_best_ip.txt");
            AddDefault("newtrackon-stable", "https://newtrackon.com/api/stable");
            foreach (var source in state.TorrentTrackerSources.Where(source => source.UpdatedAt.HasValue))
                state.TorrentTrackerLibrary = MergeTrackerLibrary(state.TorrentTrackerLibrary, source.Trackers,
                    new Uri(source.Address).Host, source.UpdatedAt!.Value);
            state.TorrentTrackerDefaultsSeeded = true;
        }
        if (!state.TorrentTrackerExtraSourcesSeeded)
        {
            AddDefault("xiu2-public-trackers", "https://raw.githubusercontent.com/XIU2/TrackersListCollection/master/all.txt");
            AddDefault("newtrackon-live", "https://newtrackon.com/api/live");
            AddDefault("debian-tracker-metadata", "https://cdimage.debian.org/debian-cd/current/amd64/bt-cd/debian-13.8.0-amd64-netinst.iso.torrent", automatic: false);
            AddDefault("ubuntu-tracker-metadata", "https://releases.ubuntu.com/noble/ubuntu-24.04.5.1-desktop-amd64.iso.torrent", automatic: false);
            state.TorrentTrackerExtraSourcesSeeded = true;
        }
        if (!state.TorrentWebsiteCandidatesSeeded)
        {
            using var stream = typeof(Engine).Assembly.GetManifestResourceStream("ObservedPublicTorrentTrackers.json");
            var discovered = stream is null ? null :
                System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, string[]>>(stream, Storage.Json);
            if (discovered is not null)
            {
                var existing = state.TorrentTrackerLibrary.Select(item => item.Address).ToHashSet(StringComparer.Ordinal);
                foreach (var (host, addresses) in discovered)
                {
                    state.TorrentTrackerLibrary = MergeTrackerLibrary(state.TorrentTrackerLibrary,
                        addresses.Where(address => !Uri.TryCreate(address, UriKind.Absolute, out var uri) || !existing.Contains(uri.AbsoluteUri)),
                        "Magnetlink · " + host + " · Unchecked", new DateTimeOffset(2026, 12, 9, 0, 0, 0, TimeSpan.Zero),
                        validated: false);
                }
            }
            state.TorrentWebsiteCandidatesSeeded = true;
        }

        void AddDefault(string id, string url, bool automatic = true)
        {
            if (state.TorrentTrackerSources.Count < 16 && !state.TorrentTrackerSources.Any(source => source.Address == url))
                state.TorrentTrackerSources.Add(new(id, url, null, automatic, []));
        }
    }

    public SavedTorrentTracker[] TorrentTrackerLibrary()
    {
        lock (gate) return state.TorrentTrackerLibrary.ToArray();
    }

    internal static List<SavedTorrentTracker> MergeTrackerLibrary(IEnumerable<SavedTorrentTracker> previous,
        IEnumerable<string> addresses, string source, DateTimeOffset time, bool validated = true)
    {
        var library = previous.ToDictionary(tracker => tracker.Address, StringComparer.Ordinal);
        foreach (var address in addresses.Where(IsPublicTrackerLiteral))
        {
            var uri = new Uri(address);
            if (uri.Query.Length != 0 ||
                (uri.AbsolutePath is not ("/announce" or "/announce.php") &&
                 !(uri.Scheme == "udp" && uri.AbsolutePath is "" or "/"))) continue;
            var key = uri.AbsoluteUri;
            if (!library.TryGetValue(key, out var existing))
                library[key] = new(key, source, time, time);
            else if (validated && UnverifiedTrackerCandidate(existing))
                library[key] = existing with { Source = source, LastSeen = time };
            else if (time > existing.LastSeen)
                library[key] = existing with { LastSeen = time };
        }
        return library.Values.OrderBy(UnverifiedTrackerCandidate)
            .ThenByDescending(tracker => tracker.LastSeen)
            .ThenBy(tracker => tracker.Address, StringComparer.Ordinal).Take(4096).ToList();
    }

    public async Task<TorrentTrackerInspection[]> ImportTorrentTrackers(IEnumerable<string> files, CancellationToken token)
    {
        var reports = new List<TorrentTrackerInspection>();
        foreach (var file in files)
        {
            if (reports.Count >= 128) throw new FormatException(I18n.Diagnostic("Please select up to 128 torrent files per import.", "31458f8cb4c0"));
            await using var stream = File.OpenRead(file);
            reports.Add(Torrent.InspectTrackers(await Torrent.ReadBounded(stream, Torrent.MaxMetadata, token)));
        }
        lock (gate)
        {
            var old = state.TorrentTrackerLibrary;
            var updated = old;
            for (int i = 0; i < reports.Count; i++)
            {
                var report = reports[i];
                if (report.Private) continue;
                var next = MergeTrackerLibrary(updated, report.Trackers, "Public torrent", DateTimeOffset.UtcNow);
                var previousAddresses = updated.Select(tracker => tracker.Address).ToHashSet(StringComparer.Ordinal);
                reports[i] = report with { NewTrackers = next.Count(tracker => !previousAddresses.Contains(tracker.Address)) };
                updated = next;
            }
            state.TorrentTrackerLibrary = updated;
            try { if (!old.SequenceEqual(updated)) Storage.Save(state); }
            catch { state.TorrentTrackerLibrary = old; throw; }
            torrentPolicyCache = null;
        }
        return reports.ToArray();
    }

    private void LearnQueuedTorrentTrackers(IEnumerable<DownloadItem> jobs)
    {
        var trackers = jobs.Where(job => job.Kind == "torrent" && job.TorrentData is not null && job.TorrentPeerSources?.Trackers != false)
            .Select(job => Torrent.InspectTrackers(Convert.FromBase64String(job.TorrentData!)))
            .Where(report => !report.Private).SelectMany(report => report.Trackers);
        var updated = MergeTrackerLibrary(state.TorrentTrackerLibrary, trackers, "Public torrent", DateTimeOffset.UtcNow);
        if (state.TorrentTrackerLibrary.SequenceEqual(updated)) return;
        state.TorrentTrackerLibrary = updated;
        torrentPolicyCache = null;
    }

    private void RememberTorrentTrackers(Uri[] trackers)
    {
        if (trackers.Length == 0) return;
        lock (gate)
        {
            var previous = state.TorrentTrackerLibrary;
            var updated = MergeTrackerLibrary(previous, trackers.Select(uri => uri.AbsoluteUri), "Public torrent", DateTimeOffset.UtcNow);
            if (previous.SequenceEqual(updated)) return;
            state.TorrentTrackerLibrary = updated;
            try { Storage.Save(state); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                state.TorrentTrackerLibrary = previous;
                return;
            }
            torrentPolicyCache = null;
        }
    }

    public TorrentTrackerSourceView[] TorrentTrackerSources()
    {
        lock (gate) return state.TorrentTrackerSources.Select(TrackerSourceView).ToArray();
    }

    public TorrentTrackerSourceView AddTorrentTrackerSource(string address, string? routeId, bool automatic)
    {
        var uri = Services.Url(address.Trim());
        if (uri.Fragment.Length != 0 || address.Length > 2048 || IsOverlayHost(uri.IdnHost))
            throw new FormatException(I18n.Diagnostic("Enter an HTTPS address for the tracker list.", "8cf2c852b0a5"));
        lock (gate)
        {
            if (routeId is not null && !state.Profiles.Any(profile => profile.Id == routeId && profile.Type != "tor"))
                throw new FormatException(I18n.Diagnostic("The VPN profile of the tracker list is missing.", "1c8953d1bd76"));
            if (state.TorrentTrackerSources.Any(source => source.Address == uri.AbsoluteUri))
                throw new FormatException(I18n.Diagnostic("The tracker list address is already stored.", "2038177be461"));
            if (state.TorrentTrackerSources.Count >= 16) throw new FormatException(I18n.Diagnostic("Up to 16 tracker lists are possible.", "82654237572c"));
            var source = new TorrentTrackerSource(Guid.NewGuid().ToString("N")[..12], uri.AbsoluteUri, routeId, automatic, []);
            state.TorrentTrackerSources.Add(source);
            try { Storage.Save(state); }
            catch { state.TorrentTrackerSources.Remove(source); throw; }
            return TrackerSourceView(source);
        }
    }

    public void RemoveTorrentTrackerSource(string id)
    {
        lock (gate)
        {
            var index = state.TorrentTrackerSources.FindIndex(source => source.Id == id);
            if (index < 0) return;
            var removed = state.TorrentTrackerSources[index];
            state.TorrentTrackerSources.RemoveAt(index);
            try { Storage.Save(state); }
            catch { state.TorrentTrackerSources.Insert(index, removed); throw; }
            torrentPolicyCache = null;
        }
    }

    public async Task<TorrentTrackerSourceView> RefreshTorrentTrackerSource(string id, CancellationToken token)
    {
        TorrentTrackerSource source;
        lock (gate)
        {
            source = state.TorrentTrackerSources.Find(item => item.Id == id) ?? throw new FormatException(I18n.Diagnostic("Tracker list is missing.", "b70a877c37fd"));
            if (!refreshingTrackerSources.Add(id)) return TrackerSourceView(source);
        }
        try
        {
            var updated = source with { CheckedAt = DateTimeOffset.UtcNow };
            try
            {
                var uri = Services.Url(source.Address);
                string? route;
                lock (gate)
                {
                    route = source.RouteId ?? Candidates().OfType<Profile>().FirstOrDefault(profile => profile.Type != "tor")?.Id;
                    if (!Services.Local(uri) && route is null)
                        throw new IOException(I18n.Diagnostic("The tracker list is waiting for a permitted VPN profile.", "4ca7ee096f50"));
                }
                var trackers = await ThroughService(uri, async (http, _, ct) =>
                {
                    using var request = new HttpRequestMessage(HttpMethod.Get, uri);
                    request.Options.Set(Transport.NoRedirect, true);
                    using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
                    response.EnsureSuccessStatusCode();
                    using var stream = await response.Content.ReadAsStreamAsync(ct);
                    if (uri.AbsolutePath.EndsWith(".torrent", StringComparison.OrdinalIgnoreCase))
                    {
                        var metadata = Torrent.InspectTrackers(await Torrent.ReadBounded(stream, Torrent.MaxMetadata, ct));
                        if (metadata.Private) throw new IOException(I18n.Diagnostic("Private torrent files are not taken as a tracker source.", "149d827b5184"));
                        return metadata.Trackers.Where(IsPublicTrackerLiteral).ToArray();
                    }
                    return ParseTrackerSource(await Torrent.ReadBounded(stream, 256 * 1024, ct));
                }, token, route, TimeSpan.FromSeconds(22));
                updated = updated with { Trackers = trackers, UpdatedAt = DateTimeOffset.UtcNow, Problem = null };
            }
            catch (Exception error) when (!token.IsCancellationRequested && !lifetime.IsCancellationRequested && ProbeError(error))
            { updated = updated with { Problem = Outcome(error) }; }
            lock (gate)
            {
                var index = state.TorrentTrackerSources.IndexOf(source);
                if (index < 0) return TrackerSourceView(source);
                state.TorrentTrackerSources[index] = updated;
                var previous = state.TorrentTrackerLibrary;
                if (updated.Problem is null && updated.UpdatedAt is { } time)
                {
                    var candidateFeed = IsSupplementalTrackerFeed(source.Address);
                    var label = candidateFeed ? $"Tracker source · {source.Address} · Unchecked" : new Uri(source.Address).Host;
                    state.TorrentTrackerLibrary = MergeTrackerLibrary(previous, updated.Trackers, label, time, validated: !candidateFeed);
                }
                try { Storage.Save(state); }
                catch
                {
                    state.TorrentTrackerSources[index] = source;
                    state.TorrentTrackerLibrary = previous;
                    throw;
                }
                torrentPolicyCache = null;
                return TrackerSourceView(updated);
            }
        }
        finally { lock (gate) refreshingTrackerSources.Remove(id); }
    }

    private void ScheduleTrackerRefresh()
    {
        if (trackerRefresh?.IsCompleted == false) return;
        var now = DateTimeOffset.UtcNow;
        var pending = state.TorrentTrackerSources.FirstOrDefault(source => source.Automatic && !refreshingTrackerSources.Contains(source.Id) &&
            (source.CheckedAt is null || now - source.CheckedAt > (source.Problem is null ? TimeSpan.FromDays(1) : TimeSpan.FromHours(1))));
        if (pending is null) return;
        trackerRefresh = Task.Run(async () =>
        {
            try { await RefreshTorrentTrackerSource(pending.Id, lifetime.Token); }
            catch (Exception error) when (ProbeError(error) || error is UnauthorizedAccessException)
            {
                // A failed save leaves the last usable list intact. Avoid spinning on write errors.
                try { await Task.Delay(TimeSpan.FromMinutes(1), lifetime.Token); }
                catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
            }
        });
    }

    private static TorrentTrackerSourceView TrackerSourceView(TorrentTrackerSource source) =>
        new(source.Id, source.Address, source.RouteId, source.Automatic, source.Trackers.Length, source.CheckedAt, source.UpdatedAt, source.Problem);

    internal static string[] ParseTrackerSource(byte[] bytes)
    {
        var parsed = Encoding.UTF8.GetString(bytes).TrimStart('\uFEFF').Split('\n', StringSplitOptions.TrimEntries)
            .Where(line => line.Length is > 0 and <= 2048 && IsPublicTrackerLiteral(line))
            .Distinct(StringComparer.Ordinal).Take(3000).ToArray();
        return parsed.Length == 0 ? throw new IOException(I18n.Diagnostic("The tracker list does not contain any usable public addresses.", "8499349129e2")) : parsed;
    }

    private static bool IsPublicTrackerLiteral(string line)
    {
        if (!Uri.TryCreate(line, UriKind.Absolute, out var uri) || uri.Scheme is not ("https" or "http" or "udp") ||
            uri.UserInfo.Length != 0 || uri.Fragment.Length != 0 || IsOverlayHost(uri.Host) ||
            (uri.Scheme == "udp" && uri.Port is < 1 or > 65535) ||
            uri.IdnHost.StartsWith("private.", StringComparison.OrdinalIgnoreCase)) return false;
        if (!IPAddress.TryParse(uri.IdnHost.Trim('[', ']'), out var ip))
            return uri.HostNameType == UriHostNameType.Dns && uri.Host.Contains('.') &&
                !uri.Host.TrimEnd('.').EndsWith(".local", StringComparison.OrdinalIgnoreCase) &&
                !uri.Host.TrimEnd('.').EndsWith(".localhost", StringComparison.OrdinalIgnoreCase);
        return IsPublicTrackerAddress(ip);
    }

    internal static bool IsPublicTrackerAddress(IPAddress ip)
    {
        if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
        if (IPAddress.IsLoopback(ip) || ip.IsIPv6LinkLocal || ip.IsIPv6Multicast || ip.IsIPv6UniqueLocal) return false;
        var address = ip.GetAddressBytes();
        return address.Length == 4
            ? address[0] is > 0 and < 224 and not (10 or 127) &&
                !(address[0] == 192 && address[1] == 168 || address[0] == 169 && address[1] == 254 ||
                  address[0] == 172 && address[1] is >= 16 and <= 31 || address[0] == 100 && address[1] is >= 64 and <= 127)
            : (address[0] & 0xe0) == 0x20;
    }
}
