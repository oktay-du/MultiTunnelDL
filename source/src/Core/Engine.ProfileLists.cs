using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;

namespace MultiTunnelDL.Core;

public sealed record ProfileListRun(DateTimeOffset StartedAt, DateTimeOffset FinishedAt, string Outcome,
    int Added, int Known, int Warnings, string? ErrorCode = null, string? ContentSha256 = null,
    bool? ContentChanged = null, string[]? AddedProfileIds = null)
{
    public string? Id { get; init; }
    public string? RouteId { get; init; }
    public int? DecodedUtf8Bytes { get; init; }
    public string? ReviewRevision { get; init; }
    public int[]? SelectedIndices { get; init; }
    public int? UnselectedNewProfiles { get; init; }
}
public sealed record ProfileListSource(string Id, string Name, string Location, string? Route,
    DateTimeOffset? UpdatedAt = null, int Added = 0, int Known = 0, int Warnings = 0,
    string[]? TorrentPending = null, int TorrentChecked = 0, int TorrentPassed = 0)
{
    public ProfileListRun[]? RecentRuns { get; init; }
    public string? ContentSha256 { get; init; }
    public DateTimeOffset? ContentChangedAt { get; init; }
}
public sealed record ProfileListView(string Id, string Name, string Origin, DateTimeOffset? UpdatedAt, int Added, int Known, int Warnings,
    int TorrentPending, int TorrentChecked, int TorrentPassed)
{
    public string? Host { get; init; }
    public string? RouteId { get; init; }
    public ProfileListRun[] RecentRuns { get; init; } = [];
    public string? ContentSha256 { get; init; }
    public DateTimeOffset? ContentChangedAt { get; init; }
}
public sealed record ProfileListUpdate(ProfileListView Source, ImportResult Result);
public sealed record ProfileListInput(string? Location, string? Route = null, string? Label = null,
    string? ExpectedSha256 = null, string? ExpectedRevision = null);
public sealed record ProfileListPreviewInput(string? Id = null, string? Path = null, int Offset = 0, int Limit = 100,
    string? ExpectedRevision = null);
public sealed record ProfileListEntry(int Index, string Name, string Kind, bool New);
public sealed record ProfileListSelection(string? Id = null, string? Path = null, int[]? Indices = null, string? ExpectedRevision = null,
    string? ExpectedSha256 = null);
public sealed record ProfileListKindCount(string Kind, int Count)
{
    public int NewProfiles { get; init; }
    public int DuplicateProfiles => Count - NewProfiles;
}
public sealed record ProfileListPreview(string? Id, string Name, long FileBytes, string Sha256, string? LastImportedSha256)
{
    public bool? Changed => LastImportedSha256 is null ? null : LastImportedSha256 != Sha256;
    public string? Revision { get; init; }
    public int ParsedProfiles { get; init; }
    public int NewProfiles { get; init; }
    public int DuplicateProfiles { get; init; }
    public int Warnings { get; init; }
    public ProfileListKindCount[] Protocols { get; init; } = [];
    public ProfileListEntry[] Entries { get; init; } = [];
    public int Offset { get; init; }
    public int? NextOffset { get; init; }
}

public sealed class ProfileListChangedException(string currentSha256) : IOException(
    "The profile list has been changed since the preview. Show the new status before importing.")
{
    public string CurrentSha256 { get; } = currentSha256;
}

public sealed class ProfileListReviewChangedException(string currentRevision, string currentSha256) : IOException(
    "The proposed takeover has changed since the preview. Open the preview again.")
{
    public string CurrentRevision { get; } = currentRevision;
    public string CurrentSha256 { get; } = currentSha256;
}

public sealed partial class Engine
{
    private readonly HashSet<ProfileListKey> refreshingProfileLists = [];

    private readonly record struct ProfileListKey(string Location, string? Route);
    private static ProfileListKey KeyFor(ProfileListSource source) =>
        new(source.Route is null ? source.Location.ToUpperInvariant() : source.Location, source.Route);
    public ProfileListView[] ProfileLists()
    {
        lock (gate) return state.ProfileLists.Select(ListView).ToArray();
    }

    internal static ProfileListView[] SavedProfileLists() => Storage.Read().ProfileLists.Select(ListView).ToArray();

    public ProfileListView ProfileListDetails(string id)
    {
        lock (gate) return ListView(RequireProfileList(state, id));
    }

    internal static ProfileListView SavedProfileListDetails(string id) => ListView(RequireProfileList(Storage.Read(), id));

    public ProfileListRun ProfileListRunReceipt(string sourceId, string runId)
    {
        lock (gate) return FindProfileListRun(state, sourceId, runId);
    }

    internal static ProfileListRun SavedProfileListRunReceipt(string sourceId, string runId) =>
        FindProfileListRun(Storage.Read(), sourceId, runId);

    private static ProfileListRun FindProfileListRun(State state, string sourceId, string runId)
    {
        if (!Guid.TryParseExact(runId, "N", out var key)) throw new FormatException(I18n.Diagnostic("Enter the list retrieval identifier.", "9c7dae3f7783"));
        string id = key.ToString("N");
        var run = RequireProfileList(state, sourceId).RecentRuns?.FirstOrDefault(item => item.Id == id)
            ?? throw new FileNotFoundException(I18n.Diagnostic("The retrieval is not saved for this profile list.", "9c39d140c469"));
        return CopyProfileListRun(run);
    }

    private static ProfileListRun CopyProfileListRun(ProfileListRun run) => run with
    { AddedProfileIds = run.AddedProfileIds?.ToArray(), SelectedIndices = run.SelectedIndices?.ToArray() };

    private static ProfileListSource RequireProfileList(State state, string id) =>
        state.ProfileLists.Find(item => item.Id == id) ?? throw new FileNotFoundException(I18n.Diagnostic("The saved profile list was not found.", "a18fe2e70b00"));

    public Task<ProfileListPreview> PreviewProfileList(ProfileListPreviewInput request, CancellationToken token)
    {
        ProfileListSource? source;
        Profile[] profiles;
        lock (gate)
        {
            source = request.Id is { } id ? RequireProfileList(state, id) : null;
            profiles = state.Profiles.ToArray();
        }
        return PreviewLocalProfileList(request, source, profiles, token);
    }

    internal static Task<ProfileListPreview> PreviewSavedProfileList(ProfileListPreviewInput request, CancellationToken token)
    {
        var saved = Storage.Read();
        return PreviewLocalProfileList(request, request.Id is { } id ? RequireProfileList(saved, id) : null, saved.Profiles, token);
    }

    private static async Task<ProfileListPreview> PreviewLocalProfileList(ProfileListPreviewInput request, ProfileListSource? source,
        IReadOnlyList<Profile> existing, CancellationToken token)
    {
        if (request.Offset < 0 || request.Limit is < 1 or > 200)
            throw new FormatException(I18n.Diagnostic("1 to 200 entries from position 0 are possible per preview page.", "faf9f9b47b2e"));
        if ((source is null) == (request.Path is null) || source?.Route is not null)
            throw new FormatException(I18n.Diagnostic("Select a saved local profile list or local file path.", "ec2e48cd3213"));
        string location = LocalShareFiles.ValidateVolumePath(Path.GetFullPath(source?.Location ?? request.Path!));
        (string text, long bytes) = await ReadLocalProfileList(location, token);
        token.ThrowIfCancellationRequested();
        var name = source?.Name ?? Path.GetFileName(location);
        string sha256 = ProfileListSha256(text);
        var review = ReviewLocalProfileImport(text, name, location, sha256, existing);
        if (request.ExpectedRevision is { } expected && !review.Revision.Equals(expected, StringComparison.OrdinalIgnoreCase))
            throw new ProfileListReviewChangedException(review.Revision, sha256);
        var added = review.Added.ToHashSet(ReferenceEqualityComparer.Instance);
        var entries = review.Parsed.Skip(request.Offset).Take(request.Limit).Select((profile, index) =>
            new ProfileListEntry(request.Offset + index, ProfileListLabel(profile), profile.Type, added.Contains(profile))).ToArray();
        return new(source?.Id, name, bytes, sha256, source?.ContentSha256)
        {
            Revision = review.Revision, ParsedProfiles = review.Parsed.Count, NewProfiles = review.Added.Length,
            Entries = entries, Offset = request.Offset, NextOffset = request.Offset < review.Parsed.Count - entries.Length
                ? request.Offset + entries.Length : null,
            DuplicateProfiles = review.Parsed.Count - review.Added.Length, Warnings = review.Warnings.Count,
            Protocols = review.Parsed.GroupBy(profile => profile.Type, StringComparer.Ordinal).OrderBy(group => group.Key)
                .Select(group => new ProfileListKindCount(group.Key, group.Count())
                { NewProfiles = review.Added.Count(profile => profile.Type == group.Key) }).ToArray()
        };
    }

    private static string ProfileListLabel(Profile profile)
    {
        if (!profile.Name.Contains("://", StringComparison.Ordinal)) return profile.Name;
        return Uri.TryCreate(profile.Name, UriKind.Absolute, out var address) && address.Host.Length > 0
            ? address.Authority : profile.Type;
    }

    private sealed record LocalProfileImportReview(List<Profile> Parsed, Profile[] Added, List<string> Warnings, string Revision);

    private static LocalProfileImportReview ReviewLocalProfileImport(string text, string name, string location, string sha256,
        IReadOnlyList<Profile> existing)
    {
        var prepared = PrepareRememberedList(text, name, null, existing.FirstOrDefault(IsWarpLayer));
        var parsed = ParseProfileInputs(prepared.Inputs, prepared.Warnings, sourceName: name);
        var added = NewProfileEntries(existing, parsed);
        var newIds = added.ToHashSet(ReferenceEqualityComparer.Instance);
        var json = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(new
        {
            Location = OperatingSystem.IsWindows() ? location.ToUpperInvariant() : location, Name = name, Sha256 = sha256,
            Entries = parsed.Select(profile => new { profile.Id, profile.Type, profile.Name, New = newIds.Contains(profile) }),
            Warnings = prepared.Warnings.Count
        }, Storage.Json);
        return new(parsed, added, prepared.Warnings, Convert.ToHexStringLower(SHA256.HashData(json)));
    }

    private static async Task<(string Text, long Bytes)> ReadLocalProfileList(string location, CancellationToken token)
    {
        await using var file = LocalShareFiles.Open(location);
        return (await Profiles.ReadAsync(file, token), file.Length);
    }

    private static string ProfileListSha256(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    public async Task<ProfileListUpdate> AddProfileList(string location, string? route, CancellationToken token, string? label = null,
        string? expectedSha256 = null, string? expectedRevision = null)
    {
        string name;
        route = string.IsNullOrWhiteSpace(route) ? null : route.Trim();
        if (route is not null)
        {
            var url = WebUrl(location);
            name = string.IsNullOrWhiteSpace(label) ? url.IdnHost : label.Trim();
            if (name.Length > 100 || name.Any(char.IsControl))
                throw new FormatException(I18n.Diagnostic("The list name must be shorter and must not contain any control marks.", "7ef8fc95589f"));
            location = url.AbsoluteUri;
        }
        else
        {
            location = LocalShareFiles.ValidateVolumePath(Path.GetFullPath(location));
            name = Path.GetFileName(location);
            if (name.Length == 0) throw new FormatException(I18n.Diagnostic("Select an existing profile list.", "8f4f9e473923"));
        }
        var source = new ProfileListSource(Guid.NewGuid().ToString("N"), name, location, route);
        lock (gate) source = state.ProfileLists.Find(item => KeyFor(item) == KeyFor(source)) ?? source;
        return await RefreshProfileList(source, token, expectedSha256, expectedRevision);
    }

    public async Task<ProfileListUpdate> UpdateProfileList(string id, CancellationToken token, string? expectedSha256 = null,
        string? expectedRevision = null)
    {
        ProfileListSource source;
        lock (gate) source = RequireProfileList(state, id);
        return await RefreshProfileList(source, token, expectedSha256, expectedRevision);
    }

    public Task<ProfileListUpdate> ImportProfileListSelection(ProfileListSelection request, CancellationToken token)
    {
        if ((request.Id is null) == (request.Path is null) || request.ExpectedRevision is not { Length: 64 } revision ||
            !revision.All(char.IsAsciiHexDigit) || request.Indices is not { Length: > 0 and <= 500 } entered ||
            entered.Any(index => index < 0) || entered.Distinct().Count() != entered.Length)
            throw new FormatException(I18n.Diagnostic("Select a local profile list, its preview and 1 to 500 unique entry numbers.", "74fe623d95e3"));
        ProfileListSource source;
        lock (gate)
        {
            if (request.Id is { } id) source = RequireProfileList(state, id);
            else
            {
                var path = LocalShareFiles.ValidateVolumePath(Path.GetFullPath(request.Path!));
                if (Path.GetFileName(path) is not { Length: > 0 } label) throw new FormatException("Select a local profile file.");
                source = new(Guid.NewGuid().ToString("N"), label, path, null);
                source = state.ProfileLists.Find(item => KeyFor(item) == KeyFor(source)) ?? source;
            }
        }
        return RefreshProfileList(source, token, request.ExpectedSha256, revision, entered.Order().ToArray());
    }

    private async Task<ProfileListUpdate> RefreshProfileList(ProfileListSource source, CancellationToken token, string? expectedSha256,
        string? expectedRevision, int[]? selectedIndices = null)
    {
        if (expectedSha256 is { } digest && (digest.Length != 64 || !digest.All(Uri.IsHexDigit)))
            throw new FormatException(I18n.Diagnostic("The checksum of the profile list shall consist of 64 hexadecimal characters.", "d29fd06a7da0"));
        if (expectedRevision is not null && (source.Route is not null || expectedRevision.Length != 64 || !expectedRevision.All(Uri.IsHexDigit)))
            throw new FormatException(I18n.Diagnostic("The preview requires a local profile list and 64 hexadecimal characters.", "ff957443848f"));
        var key = KeyFor(source);
        lock (gate)
            if (!refreshingProfileLists.Add(key)) throw new IOException(I18n.Diagnostic("This profile list is already updated.", "5bab3ffcd9bb"));
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token, token);
        var started = DateTimeOffset.UtcNow;
        try
        {
            if (source.Route is string route)
                return await ReadSubscription(source.Location, route, (text, _, ct) => ImportAndRecord(text, ct), linked.Token);
            var (text, _) = await ReadLocalProfileList(source.Location, linked.Token);
            return ImportAndRecord(text, linked.Token);
        }
        catch (Exception error) when (error is IOException or FormatException or UnauthorizedAccessException or
            HttpRequestException or DecoderFallbackException or OperationCanceledException)
        {
            RecordRefreshFailure(source, started, error);
            throw;
        }
        finally { lock (gate) refreshingProfileLists.Remove(key); }

        ProfileListUpdate ImportAndRecord(string text, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            string sha256 = ProfileListSha256(text);
            if (expectedSha256 is not null && !sha256.Equals(expectedSha256, StringComparison.OrdinalIgnoreCase))
                throw new ProfileListChangedException(sha256);
            ProfileListSource? saved = null;
            string? acceptedRevision = null;
            int? unselectedNewProfiles = null;
            ImportResult result;
            if (expectedRevision is null) result = ImportRememberedList(text, source.Name, saveWithSource: Save);
            else
            {
                lock (gate)
                {
                    var review = ReviewLocalProfileImport(text, source.Name, source.Location, sha256, state.Profiles);
                    if (!review.Revision.Equals(expectedRevision, StringComparison.OrdinalIgnoreCase))
                        throw new ProfileListReviewChangedException(review.Revision, sha256);
                    acceptedRevision = review.Revision;
                    if (selectedIndices is null)
                        result = CommitProfileImport(review.Parsed, review.Added, review.Warnings, false, source.Name, Save);
                    else
                    {
                        var added = review.Added.ToHashSet(ReferenceEqualityComparer.Instance);
                        if (selectedIndices.Any(index => index >= review.Parsed.Count || !added.Contains(review.Parsed[index])))
                            throw new FormatException(I18n.Diagnostic("Select new entries from the confirmed preview.", "90e15357460c"));
                        var selected = selectedIndices.Select(index => review.Parsed[index]).ToArray();
                        unselectedNewProfiles = review.Added.Length - selected.Length;
                        result = CommitProfileImport(selected, selected, review.Warnings, false, source.Name, Save);
                    }
                }
            }
            return new(ListView(saved!), result);

            void Save(ImportResult imported)
            {
                ct.ThrowIfCancellationRequested();
                saved = SaveProfileList(source, imported, started, sha256, Encoding.UTF8.GetByteCount(text), acceptedRevision,
                    selectedIndices, unselectedNewProfiles);
            }
        }
    }

    private void RecordRefreshFailure(ProfileListSource source, DateTimeOffset started, Exception error)
    {
        lock (gate)
        {
            int index = state.ProfileLists.FindIndex(item => item.Id == source.Id);
            if (index < 0) return;
            source = state.ProfileLists[index];
            string code = error switch
            {
                ProfileListChangedException or ProfileListReviewChangedException => "review_changed",
                FileNotFoundException or DirectoryNotFoundException => "file_missing",
                FormatException or System.Text.DecoderFallbackException => "invalid_input",
                UnauthorizedAccessException => "access_denied",
                HttpRequestException => "request_failed",
                OperationCanceledException => "cancelled",
                _ => "unavailable"
            };
            string outcome = code is "cancelled" or "review_changed" ? code : "failed";
            var mismatchedReview = error as ProfileListReviewChangedException;
            var observed = (error as ProfileListChangedException)?.CurrentSha256 ?? mismatchedReview?.CurrentSha256;
            var run = new ProfileListRun(started, DateTimeOffset.UtcNow, outcome, 0, 0, 0, code, observed,
                observed is not null && source.ContentSha256 is { } previous ? !observed.Equals(previous, StringComparison.OrdinalIgnoreCase) : null)
            { Id = Guid.NewGuid().ToString("N"), RouteId = source.Route, ReviewRevision = mismatchedReview?.CurrentRevision };
            try { StoreProfileList(index, AppendListRun(source, run)); }
            catch (Exception saveError) when (saveError is IOException or UnauthorizedAccessException)
            {
                // Report the original refresh failure to the caller. The last successfully stored history stays readable.
            }
        }
    }

    private sealed record PreparedProfileList((string Data, string Name)[] Inputs, List<string> Warnings, bool WarpTemplate = false, bool IgnoreLayout = false);

    private ImportResult ImportRememberedList(string text, string name, string? fileName = null, ProfileImportGrouping? layout = null,
        string? sourceRegion = null, bool activate = false, Action<ImportResult>? saveWithSource = null)
    {
        Profile? localWarp;
        lock (gate) localWarp = state.Profiles.Find(IsWarpLayer);
        var prepared = PrepareRememberedList(text, name, fileName, localWarp);
        return ImportProfiles(prepared.Inputs, prepared.Warnings, activate && !prepared.WarpTemplate, name,
            prepared.IgnoreLayout ? null : layout, prepared.IgnoreLayout ? null : sourceRegion, saveWithSource: saveWithSource);
    }

    private static PreparedProfileList PrepareRememberedList(string text, string name, string? fileName, Profile? localWarp)
    {
        if (NormalizeProxyExport(text) is { } normalized) return new([(normalized, fileName ?? name)], []);
        if (text.StartsWith("*vpn_servers", StringComparison.Ordinal) && text.Contains(",OpenVPN_ConfigData_Base64", StringComparison.Ordinal))
            return PrepareVpnGateList(text);
        JsonObject? preset = null;
        if (text.AsSpan().TrimStart().StartsWith("{"))
        {
            try { preset = JsonNode.Parse(text) as JsonObject; }
            catch (System.Text.Json.JsonException) { }
        }
        if (preset?["endpoints"] is not JsonArray endpoints ||
            !endpoints.OfType<JsonObject>().Any(item => item["type"]?.ToString() == "warp") ||
            preset["outbounds"] is not JsonArray outbounds ||
            !outbounds.OfType<JsonObject>().Any(item => item["type"]?.ToString() == "psiphon" && item["config"] is null))
            return new([(text, fileName ?? name)], []);

        var hints = new List<string> { "WARP template with local registration is used. Hiddify scanners and profile references are not a standard WireGuard profile." };
        var nodes = new JsonArray(outbounds.OfType<JsonObject>().Select(item =>
            item["type"]?.ToString() == "psiphon" && item["config"] is null
                ? (JsonNode)Profiles.PublicPsiphonProfile("auto")
                : item.DeepClone()).ToArray());
        if (localWarp is not null)
        {
            var wireguard = JsonNode.Parse(localWarp.Data)!.AsObject();
            wireguard["tag"] = localWarp.Name;
            nodes.Add(wireguard);
        }
        else hints[0] = "The WARP template requires a locally registered WARP profile.";
        return new([(nodes.ToJsonString(), name)], hints, WarpTemplate: true, IgnoreLayout: true);
    }

    private static PreparedProfileList PrepareVpnGateList(string text)
    {
        List<(string, string)> configurations = [];
        List<string> warnings = [];
        var rows = text.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        foreach (var row in rows.Skip(2).Where(row => row[0] is not ('#' or '*')).Take(12))
        {
            // Only the first and last CSV fields are needed. Neither a DDNS name nor base64 contains a comma.
            var first = row.IndexOf(',');
            var last = row.LastIndexOf(',');
            if (first < 1 || first == last) continue;
            var host = row[..first].Trim('"');
            if (Uri.CheckHostName(host) == UriHostNameType.Unknown) continue;
            try
            {
                var configuration = System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(row[(last + 1)..].Trim('"')));
                configurations.Add((configuration, $"VPN Gate {host}.ovpn"));
            }
            catch (FormatException) { warnings.Add($"VPN Gate {host} · Invalid OpenVPN export."); }
        }
        return new([.. configurations], warnings, IgnoreLayout: true);
    }

    private ProfileListSource SaveProfileList(ProfileListSource source, ImportResult result, DateTimeOffset started, string sha256,
        int decodedUtf8Bytes, string? reviewRevision, int[]? selectedIndices, int? unselectedNewProfiles)
    {
        int index = state.ProfileLists.FindIndex(item => KeyFor(item) == KeyFor(source));
        if (index >= 0) source = state.ProfileLists[index];
        var addedIds = result.AddedProfileIds.ToHashSet(StringComparer.Ordinal);
        var eligible = state.Profiles.Where(profile => addedIds.Contains(profile.Id) &&
            Transport.ProfileSupportsTrackerUdp(profile)).Select(profile => profile.Id);
        bool changed = source.ContentSha256 != sha256;
        var now = DateTimeOffset.UtcNow;
        var updated = source with { UpdatedAt = now, Added = result.Added, ContentSha256 = sha256,
            ContentChangedAt = changed ? now : source.ContentChangedAt,
            Known = result.Duplicates, Warnings = result.Errors.Count,
            TorrentPending = (source.TorrentPending ?? []).Concat(eligible).Distinct(StringComparer.Ordinal).ToArray() };
        var outcome = result.Errors.Count == 0 ? "completed" : result.Added + result.Duplicates > 0 ? "partial" : "invalid";
        var run = new ProfileListRun(started, now, outcome, result.Added, result.Duplicates, result.Errors.Count,
            ContentSha256: sha256, ContentChanged: changed, AddedProfileIds: result.AddedProfileIds.ToArray())
        {
            Id = Guid.NewGuid().ToString("N"), RouteId = source.Route, DecodedUtf8Bytes = decodedUtf8Bytes,
            ReviewRevision = reviewRevision, SelectedIndices = selectedIndices?.ToArray(), UnselectedNewProfiles = unselectedNewProfiles
        };
        updated = AppendListRun(updated, run);
        StoreProfileList(index, updated);
        return updated;
    }

    private static ProfileListSource AppendListRun(ProfileListSource source, ProfileListRun run) =>
        source with { RecentRuns = [run, .. (source.RecentRuns ?? []).Take(11)] };

    private void StoreProfileList(int index, ProfileListSource updated)
    {
        var previous = index < 0 ? null : state.ProfileLists[index];
        if (previous is null) state.ProfileLists.Add(updated);
        else state.ProfileLists[index] = updated;
        try { Storage.Save(state); }
        catch
        {
            if (previous is null) state.ProfileLists.RemoveAt(state.ProfileLists.Count - 1);
            else state.ProfileLists[index] = previous;
            throw;
        }
    }

    private readonly SemaphoreSlim profileListTorrentChecks = new(1, 1);

    public async Task<ProfileListView> CheckProfileListTorrents(string id, CancellationToken token)
    {
        ProfileListSource source;
        lock (gate) source = RequireProfileList(state, id);
        if (source.TorrentPending is not { Length: > 0 }) return ListView(source);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, lifetime.Token);
        await profileListTorrentChecks.WaitAsync(linked.Token);
        try
        {
            string[] ids;
            lock (gate)
            {
                source = RequireProfileList(state, id);
                if (LauncherEnabled && !(launcherReady && state.Settings.LauncherVpnProfile == LauncherWindowsVpn) ||
                    !AppTunnelHostReady(ReadHostNetwork()))
                    throw new IOException(I18n.Diagnostic("Profile checking requires an active, filtered Windows VPN adapter.", "0549d12337e7"));
                var existing = state.Profiles.Select(profile => profile.Id).ToHashSet(StringComparer.Ordinal);
                var pending = (source.TorrentPending ?? []).Where(existing.Contains).ToArray();
                if (pending.Length != source.TorrentPending?.Length)
                {
                    source = source with { TorrentPending = pending };
                    StoreProfileList(state.ProfileLists.FindIndex(item => item.Id == id), source);
                }
                ids = pending.Take(8).ToArray();
            }
            if (ids.Length == 0) return ListView(source);
            List<TorrentRouteAudit> audits = [];
            try
            {
                await AuditTorrentRoutes(ids, result => { audits.Add(result); return ValueTask.CompletedTask; }, linked.Token, udpOnly: true);
            }
            catch (IOException) when (!linked.IsCancellationRequested && audits.Count > 0)
            {
                // Keep unfinished profiles pending when the protected adapter or launcher changes.
            }
            finally
            {
                lock (gate)
                {
                    int index = state.ProfileLists.FindIndex(item => item.Id == source.Id);
                    source = state.ProfileLists[index];
                    var done = audits.Select(audit => audit.Id).ToHashSet(StringComparer.Ordinal);
                    var passed = AdoptTorrentChecks(audits);
                    source = source with
                    {
                        TorrentPending = (source.TorrentPending ?? []).Where(id => !done.Contains(id)).ToArray(),
                        TorrentChecked = source.TorrentChecked + done.Count,
                        TorrentPassed = source.TorrentPassed + passed
                    };
                    StoreProfileList(index, source);
                }
            }
            return ListView(source);
        }
        finally { profileListTorrentChecks.Release(); }
    }

    private static ProfileListView ListView(ProfileListSource source) => new(source.Id, source.Name,
        source.Route is null ? "File" : "HTTPS", source.UpdatedAt, source.Added, source.Known, source.Warnings,
        source.TorrentPending?.Length ?? 0, source.TorrentChecked, source.TorrentPassed)
    {
        Host = source.Route is not null && Uri.TryCreate(source.Location, UriKind.Absolute, out var uri) ? uri.IdnHost : null,
        RouteId = source.Route,
        ContentSha256 = source.ContentSha256,
        ContentChangedAt = source.ContentChangedAt,
        RecentRuns = (source.RecentRuns ?? []).Select(CopyProfileListRun).ToArray()
    };
}
