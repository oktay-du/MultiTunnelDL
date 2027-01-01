using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace MultiTunnelDL.Core;

public sealed record BiglyBtProfileEntry(int Index, string? ProfileHash, string Name, string? SavedDestination,
    string? Category, string[]? Networks, string? MetadataPath, string? InfoHash, long? Bytes,
    int? SelectedFiles, int? TotalFiles, string? Revision, string Detail)
{
    public string? ImportNetwork { get; init; }
    public string[] ImportNetworks { get; init; } = [];
    public string? MetadataSource { get; init; }
    public bool? Private { get; init; }
    public bool? NeedsI2pDht { get; init; }
    public string? I2pDiscovery { get; init; }
    public TorrentPeerSources? PeerSources { get; init; }
}

public sealed record BiglyBtProfilePreview(string Path, int Total, int Offset, BiglyBtProfileEntry[] Entries)
{
    public string ProfileRevision { get; init; } = "";
    public int? NextOffset => Offset < Total && Entries.Length < Total - Offset ? Offset + Entries.Length : null;
    public int EligibleEntriesOnPage => Entries.Count(entry => entry.Revision is not null);
}

public sealed record BiglyBtProfileFileOverride(int Index, bool Selected);
public sealed record BiglyBtProfileFileInput(string? Path, int Index, string? ProfileRevision, string? EntryRevision,
    int Offset = 0, int Limit = 100, BiglyBtProfileFileOverride[]? FileOverrides = null);
public sealed record BiglyBtProfileFile(int Index, string Path, long Length, bool Selected)
{
    public bool SavedSelected { get; init; }
}
public sealed record BiglyBtProfileFiles(int Index, string Name, string ProfileRevision, string EntryRevision,
    int Total, int Selected, int Offset, int? NextOffset, BiglyBtProfileFile[] Files);

public sealed class BiglyBtProfileEntryChangedException(int index, string? currentRevision)
    : IOException(I18n.Diagnostic("The torrent entry has been changed since the profile preview.", "3858283d708f"))
{
    public int Index { get; } = index;
    public string? CurrentRevision { get; } = currentRevision;
}

public sealed record BiglyBtProfileSelection(int Index, string Revision, string? Network = null,
    BiglyBtProfileFileOverride[]? FileOverrides = null);
public sealed record BiglyBtProfileQueueInput(string? Path, BiglyBtProfileSelection[]? Entries,
    bool UseSavedDestinations = false, string? ExpectedProfileRevision = null, string? ExpectedSelectionRevision = null);
public sealed record BiglyBtProfileSelectionRow(int Index, string Name, string? InfoHash, string Network, int FileCount, long Bytes,
    string? Folder, string? NamePattern, TorrentPeerSources? PeerSources, string EntryRevision);
public sealed record BiglyBtProfileSelectionPreview(string FileName, string ProfileRevision, string Revision,
    BiglyBtProfileSelectionRow[] Entries, DownloadImportIssue[] Issues);
public sealed class BiglyBtProfileSelectionChangedException(string revision) : IOException(I18n.Diagnostic("The confirmed BiglyBT selection has changed.", "5f623a90430c"))
{
    public string CurrentRevision { get; } = revision;
}
public sealed record BiglyBtProfileOrigin(string FileName, int EntryIndex, string ProfileRevision, string EntryRevision,
    string Network, string? MetadataSource, bool UsedSavedDestination)
{
    public int FileOverrides { get; init; }
}

public sealed class BiglyBtProfileRevisionException(string currentRevision)
    : IOException(I18n.Diagnostic("The profile file has been changed.", "65baa9c765d3"))
{
    public string CurrentRevision { get; } = currentRevision;
}

internal static class BiglyBtProfile
{
    internal const int MaxPage = 50;
    internal const int MaxImport = 50;
    internal const int MaxFileOverrides = 4096;
    private const int MaxConfig = 8 * 1024 * 1024;
    private const int MaxImportBytes = 48 * 1024 * 1024;
    private static readonly string[] MetainfoKeys = ["announce", "announce-list", "httpseeds", "info", "piece layers", "url-list"];

    internal sealed record Profile(string Path, string Directory, List<Bencode> Rows, string Revision);
    private sealed record MetadataFields(Dictionary<string, Bencode> Root, byte[] Bytes);
    internal sealed record Entry(BiglyBtProfileEntry View, byte[]? Metainfo = null, string? SavedFolder = null,
        string? SavedName = null, string? Comment = null, TorrentFileList? Files = null, int[]? Selection = null, bool I2pOnly = false, bool PreferV2 = false, int FileOverrides = 0);

    private sealed record Metadata(string Path, string Source, byte[] Bytes, Torrent.ProfileTorrent Torrent, bool PreferV2);

    internal static async Task<BiglyBtProfilePreview> Preview(string path, int offset, int limit, CancellationToken token, string? expectedRevision = null)
    {
        if (offset < 0 || limit is < 1 or > MaxPage) throw new FormatException(I18n.Diagnostic("A preview page contains up to 50 profile entries.", "b76437f29d61"));
        var profile = await Read(path, token);
        VerifyRevision(profile, expectedRevision);
        var rows = new List<BiglyBtProfileEntry>(limit);
        foreach (var index in Enumerable.Range(offset, Math.Min(limit, Math.Max(0, profile.Rows.Count - offset))))
            rows.Add((await ReadEntry(profile, index, token)).View);
        return new(profile.Path, profile.Rows.Count, offset, [.. rows]) { ProfileRevision = profile.Revision };
    }

    internal static async Task<BiglyBtProfileFiles> PreviewFiles(BiglyBtProfileFileInput request, CancellationToken token)
    {
        if (request.Path is null || request.Index < 0 || request.Offset < 0 || request.Limit is < 1 or > 200 ||
            request.ProfileRevision is not { Length: 64 } || request.EntryRevision is not { Length: 64 } expected || !expected.All(Uri.IsHexDigit))
            throw new FormatException(I18n.Diagnostic("File path, profile revision, entry number and entry revision from the profile preview.", "81eb9a5ccb64"));
        var profile = await Read(request.Path, token);
        VerifyRevision(profile, request.ProfileRevision);
        var entry = request.Index < profile.Rows.Count ? await ReadEntry(profile, request.Index, token) : null;
        if (entry?.Files is not { } torrent || !string.Equals(entry.View.Revision, expected, StringComparison.OrdinalIgnoreCase))
            throw new BiglyBtProfileEntryChangedException(request.Index, entry?.View.Revision);
        var original = entry.Selection?.ToHashSet();
        var selected = ApplyFileOverrides(torrent, entry.Selection, request.FileOverrides)?.ToHashSet();
        var files = torrent.Files.Skip(request.Offset).Take(request.Limit).Select(file =>
            new BiglyBtProfileFile(file.Index, file.Path, file.Length, selected?.Contains(file.Index) != false)
            { SavedSelected = original?.Contains(file.Index) != false }).ToArray();
        int? next = request.Offset < torrent.Files.Length - files.Length ? request.Offset + files.Length : null;
        return new(request.Index, entry.View.Name, profile.Revision, entry.View.Revision!, torrent.Files.Length,
            selected?.Count ?? torrent.Files.Length, request.Offset, next, files);
    }

    internal static async Task<(Entry[] Entries, DownloadImportIssue[] Issues, string FileName, string ProfileRevision)> Prepare(string path,
        BiglyBtProfileSelection[] selections, CancellationToken token, string? expectedRevision = null)
    {
        if (selections.Length is < 1 or > MaxImport || selections.Any(value => value is null ||
            value.Index < 0 || value.Revision is not { Length: 64 } revision || !revision.All(Uri.IsHexDigit) ||
            value.Network is not (null or "public" or "i2p")) ||
            selections.Select(value => value.Index).Distinct().Count() != selections.Length)
            throw new FormatException(I18n.Diagnostic("For up to 50 selected entries, specify the number and revision from the preview.", "59bc6a3725bd"));
        var profile = await Read(path, token);
        VerifyRevision(profile, expectedRevision);
        List<Entry> selected = [];
        List<DownloadImportIssue> issues = [];
        int bytes = 0;
        foreach (var selection in selections)
        {
            if (selection.Index >= profile.Rows.Count)
            {
                issues.Add(new(selection.Index == int.MaxValue ? selection.Index : selection.Index + 1, "The profile entry has now been omitted."));
                continue;
            }
            var entry = await ReadEntry(profile, selection.Index, token);
            if (entry.Metainfo is null || !string.Equals(entry.View.Revision, selection.Revision, StringComparison.OrdinalIgnoreCase))
            {
                issues.Add(new(selection.Index + 1, entry.View.Revision is null ? entry.View.Detail :
                    "The entry has changed. Update the preview."));
                continue;
            }
            if (selection.Network is { } network)
            {
                if (!entry.View.ImportNetworks.Contains(network, StringComparer.Ordinal))
                {
                    issues.Add(new(selection.Index + 1, "The selected import network is not released for this profile entry."));
                    continue;
                }
                entry = entry with { I2pOnly = network == "i2p" };
            }
            if (selection.FileOverrides is { Length: > 0 } overrides)
            {
                try
                {
                    var updated = ApplyFileOverrides(entry.Files!, entry.Selection, overrides);
                    if (updated is { Length: 0 }) throw new FormatException(I18n.Diagnostic("Select at least one file of this torrent.", "6f5f91541c1c"));
                    entry = entry with { Selection = updated, FileOverrides = overrides.Length };
                }
                catch (FormatException error)
                {
                    issues.Add(new(selection.Index + 1, error.Message));
                    continue;
                }
            }
            bytes = checked(bytes + entry.Metainfo.Length);
            if (bytes > MaxImportBytes) throw new FormatException(I18n.Diagnostic("The selected torrent metadata exceeds 48 MiB.", "b35b6e803792"));
            selected.Add(entry);
        }
        return ([.. selected], [.. issues], Path.GetFileName(profile.Path), profile.Revision);
    }

    private static int[]? ApplyFileOverrides(TorrentFileList torrent, int[]? original, BiglyBtProfileFileOverride[]? overrides)
    {
        if (overrides is not { Length: > 0 }) return original;
        if (overrides.Length > MaxFileOverrides || overrides.Any(item => item is null || item.Index < 0 || item.Index >= torrent.Files.Length) ||
            overrides.Select(item => item.Index).Distinct().Count() != overrides.Length)
            throw new FormatException($"{I18n.Diagnostic("Give up to", "8f05f3fa808d")} {MaxFileOverrides} {I18n.Diagnostic("various valid file indices from the preview.", "aeb4c783804f")}");
        var selected = (original ?? torrent.Files.Select(file => file.Index).ToArray()).ToHashSet();
        foreach (var change in overrides)
        {
            if (change.Selected) selected.Add(change.Index);
            else selected.Remove(change.Index);
        }
        return selected.Order().ToArray();
    }

    private static async Task<Profile> Read(string path, CancellationToken token)
    {
        string fullPath = DrivePath(path) ?? throw new FormatException(I18n.Diagnostic("Select a local downloads.config or downloads.config.bak.", "bbcb7dfd7fd2"));
        string name = Path.GetFileName(fullPath);
        if (!name.Equals("downloads.config", StringComparison.OrdinalIgnoreCase) &&
            !name.Equals("downloads.config.bak", StringComparison.OrdinalIgnoreCase))
            throw new FormatException(I18n.Diagnostic("Select a downloads.config or downloads.config.bak from the Vuze/BiglyBT profile.", "5faa5b2b28e1"));
        var bytes = await ReadFile(fullPath, MaxConfig, token);
        var root = Decode(bytes);
        var rows = root.Value switch
        {
            List<Bencode> list => list,
            Dictionary<string, Bencode> map when map.GetValueOrDefault("downloads")?.Value is List<Bencode> list => list,
            _ => throw new FormatException(I18n.Diagnostic("The Vuze/BiglyBT profile does not contain a download list.", "5f1402bed0be"))
        };
        return new(fullPath, Path.GetDirectoryName(fullPath)!, rows, Convert.ToHexStringLower(SHA256.HashData(bytes)));
    }

    private static void VerifyRevision(Profile profile, string? expectedRevision)
    {
        if (expectedRevision is null) return;
        if (expectedRevision.Length != 64 || !expectedRevision.All(Uri.IsHexDigit))
            throw new FormatException(I18n.Diagnostic("The profile revision must be a preview SHA-256 identifier.", "ced87b69d74b"));
        if (!string.Equals(profile.Revision, expectedRevision, StringComparison.OrdinalIgnoreCase))
            throw new BiglyBtProfileRevisionException(profile.Revision);
    }

    private static Task<Entry> ReadEntry(Profile profile, int index, CancellationToken token) =>
        ReadEntry(profile, index, TryReadMetadata, token);

    internal static async Task<Entry> ReadEntry(Profile profile, int index,
        Func<string, CancellationToken, Task<byte[]?>> readMetadata, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var view = new BiglyBtProfileEntry(index, null, $"Entry {index + 1}", null, null, null, null, null, null,
            null, null, null, "");
        try
        {
            var row = profile.Rows[index].Map;
            var destination = Text(row, "save_dir") ?? Text(row, "path");
            var saveFile = Text(row, "save_file");
            if (saveFile is not null && !ArchiveExtraction.IsSafeFileName(saveFile)) saveFile = null;
            string? displayName = Text(row, "displayname");
            if (row.GetValueOrDefault("torrent_hash") is not { Value: ReadOnlyMemory<byte> identity } ||
                identity.Length is not (20 or 32) || !identity.Span.ContainsAnyExcept((byte)0))
                return new(view with { Detail = "The profile set lacks a usable infohash identifier." });
            string hash = Convert.ToHexStringLower(identity.Span);
            string? storedTorrent = Text(row, "torrent");
            string? fileName = TorrentFileName(storedTorrent);
            view = view with
            {
                ProfileHash = hash,
                Name = displayName ?? saveFile ?? (fileName is null ? hash : Path.GetFileNameWithoutExtension(fileName)),
                SavedDestination = destination is not null && saveFile is not null ?
                    Path.Combine(destination, saveFile) : destination,
                Category = Category(Text(row, "category"))
            };
            if (row.GetValueOrDefault("persistent")?.Value is 0L)
                return new(view with { Detail = "The entry is stored as volatile in the original client." });

            string activePath = Path.Combine(profile.Directory, "active", hash.ToUpperInvariant() + ".dat");
            Dictionary<string, Bencode>? attributes = null;
            Metadata? metadata = null;
            MetadataFields? activeMetadata = null;
            string? metadataError = null;
            if (await readMetadata(activePath, token) is { } state)
            {
                var root = Decode(state).Map;
                if (root.GetValueOrDefault("info") is { } info && MatchesHash(state, info, hash))
                {
                    activeMetadata = new(root, state);
                    attributes = root.GetValueOrDefault("azureus_private_properties")?.Map.GetValueOrDefault("attributes")?.Map ??
                        root.GetValueOrDefault("attributes")?.Map;
                    if (TryMetadata(root, state, hash, activePath, "profile-state", ref metadataError) is { } candidate)
                        metadata = candidate;
                }
            }

            view = view with
            {
                Name = Text(attributes, "displayname") ?? view.Name,
                Category = Category(Text(attributes, "category")) ?? view.Category,
                Networks = Networks(attributes) ?? Networks(row)
            };
            bool i2pOnly = view.Networks is { } networks && !networks.Contains("Public", StringComparer.OrdinalIgnoreCase) &&
                networks.Contains("I2P", StringComparer.OrdinalIgnoreCase);
            if (view.Networks is { } configured && !configured.Contains("Public", StringComparer.OrdinalIgnoreCase) && !i2pOnly)
                return new(view with { Detail = "For this stored network profile, no suitable native torrent connection is available." });

            if (metadata is null)
                foreach (var path in MetadataCandidates(profile.Directory, storedTorrent, fileName))
                {
                    try
                    {
                        if (await readMetadata(path, token) is not { } data) continue;
                        metadata = TryMetadata(Decode(data).Map, data, hash, path, "torrent-file", ref metadataError, activeMetadata);
                        if (metadata is not null) break;
                    }
                    catch (Exception error) when (error is FormatException or IOException or UnauthorizedAccessException)
                    { metadataError ??= error.Message; }
                }
            if (metadata is null)
                return new(view with { Detail = metadataError ?? "In the selected profile, torrent metadata matching the infohash is missing." });

            byte[] metainfo = metadata.Bytes;
            var file = metadata.Torrent;
            var trackers = file.Trackers;
            var sources = PeerSources(attributes, row, file.Private);
            view = view with { MetadataPath = metadata.Path, MetadataSource = metadata.Source, Private = file.Private, PeerSources = sources };
            bool eligibleI2p = trackers.Any(I2pTorrentTracker.Eligible);
            bool onlyOverlay = trackers.Length > 0 && trackers.All(uri => Engine.IsOverlayHost(uri.IdnHost));
            if (onlyOverlay)
            {
                if (!trackers.Any(uri => Engine.IsI2p(uri.IdnHost)) ||
                    view.Networks is { } declared && !declared.Contains("I2P", StringComparer.OrdinalIgnoreCase))
                    return new(view with { Detail = "There is no supported tracker for the stored network release." });
                i2pOnly = true;
            }
            if (i2pOnly) Torrent.ValidateI2pMetadata(metainfo);
            if (file.Private && sources is { Trackers: false })
                return new(view with { Detail = "The private torrent requires the tracker source turned off in the profile." });
            if (!onlyOverlay && view.Networks is null && trackers.Any(uri => Engine.IsOverlayHost(uri.IdnHost)))
                return new(view with { Detail = "For these mixed torrent metadata, the stored network release is missing." });

            bool preferV2 = metadata.PreferV2;
            bool supportsI2p = i2pOnly || view.Networks?.Contains("I2P", StringComparer.OrdinalIgnoreCase) == true &&
                (eligibleI2p || !file.Private && trackers.All(uri => Engine.IsI2p(uri.IdnHost)));
            eligibleI2p &= sources?.Trackers != false;
            string[] importNetworks = i2pOnly ? ["i2p"] : supportsI2p ? ["public", "i2p"] : ["public"];
            string? i2pDiscovery = !supportsI2p ? null : eligibleI2p ? "tracker" :
                sources is { Dht: false } ? "disabled" : "dht";
            int[]? selected = SelectedFiles(row, file.Files);
            string? folder = DrivePath(destination);
            string? name = saveFile;
            if (folder is not null && Text(row, "save_dir") is null)
            {
                name = Path.GetFileName(folder);
                if (string.Equals(name, file.Name, StringComparison.OrdinalIgnoreCase))
                    folder = Path.GetDirectoryName(folder);
                else name = null;
            }
            if (name is not null && (!ArchiveExtraction.IsSafeFileName(name) || name.Length > 180 ||
                name.IndexOfAny(['{', '}']) >= 0)) name = null;
            string? comment = Text(attributes, "comment", 500);
            view = view with
            {
                Name = Text(attributes, "displayname") ?? displayName ?? file.Name,
                ImportNetwork = i2pOnly ? "i2p" : "public",
                ImportNetworks = importNetworks,
                NeedsI2pDht = supportsI2p && !eligibleI2p,
                I2pDiscovery = i2pDiscovery,
                InfoHash = file.Files.InfoHash.ToLowerInvariant(),
                Bytes = file.Length,
                SelectedFiles = selected?.Length ?? file.Files.Files.Length,
                TotalFiles = file.Files.Files.Length,
                Detail = folder is null && destination is not null ? "Metadata checked · Select destination path in the link collector." :
                    i2pOnly && i2pDiscovery == "disabled"
                        ? "Tracker and DHT are not available for this order." :
                    i2pOnly && !eligibleI2p ? "Metadata checked · paused takeover via I2P-DHT." :
                    i2pOnly ? "Metadata checked · paused takeover via I2P possible." :
                    "Metadata checked · paused takeover possible."
            };
            string revision = Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
            {
                view, folder, name, comment, selected, i2pOnly, preferV2, metadata = Convert.ToHexStringLower(SHA256.HashData(metainfo))
            }, Storage.Json)));
            return new(view with { Revision = revision }, metainfo, folder, name, comment, file.Files, selected, i2pOnly, preferV2);
        }
        catch (Exception error) when (error is IOException or FormatException or UnauthorizedAccessException or ArgumentException or OverflowException)
        {
            return new(view with { Detail = error.Message });
        }
    }

    private static Metadata? TryMetadata(Dictionary<string, Bencode> root, byte[] bytes, string hash, string path,
        string source, ref string? error, MetadataFields? active = null)
    {
        try
        {
            if (root.GetValueOrDefault("info") is not { } info || !MatchesHash(bytes, info, hash)) return null;
            bool preferV2 = !IsV1Hash(bytes, info, hash);
            if (active?.Root.GetValueOrDefault("info") is { } savedInfo &&
                !bytes.AsSpan(info.Start, info.End - info.Start).SequenceEqual(active.Bytes.AsSpan(savedInfo.Start, savedInfo.End - savedInfo.Start)))
                return null;
            bool allowEmptyPieceLayers = source == "profile-state" && info.Map.GetValueOrDefault("meta version")?.Value is 2L;
            var data = TorrentData(new(root, bytes), active, allowEmptyPieceLayers);
            var torrent = Torrent.InspectProfileMetainfo(data, preferV2);
            return torrent.Files.InfoHash.StartsWith(hash, StringComparison.OrdinalIgnoreCase)
                ? new(path, source, data, torrent, preferV2) : null;
        }
        catch (Exception failure) when (failure is FormatException or IOException or OverflowException)
        {
            error ??= failure.Message;
            return null;
        }
    }

    private static Bencode Decode(byte[] bytes) => Bencode.Parse(bytes, allowBinaryKeys: true, maxNodes: 500_000);

    private static byte[] TorrentData(MetadataFields selected, MetadataFields? active, bool allowEmptyPieceLayers)
    {
        using var output = new MemoryStream();
        output.WriteByte((byte)'d');
        bool hasSavedTrackers = active is not null && (active.Root.ContainsKey("announce") || active.Root.ContainsKey("announce-list"));
        foreach (string key in MetainfoKeys)
        {
            var origin = key is "announce" or "announce-list"
                ? (hasSavedTrackers ? active! : selected)
                : (key != "piece layers" && active?.Root.ContainsKey(key) == true ? active : selected);
            if (origin.Root.GetValueOrDefault(key) is not { } value)
            {
                // The validator still requires real piece layers for files larger than one piece.
                if (allowEmptyPieceLayers && key == "piece layers") output.Write("12:piece layersde"u8);
                continue;
            }
            output.Write(Encoding.ASCII.GetBytes(key.Length.ToString(CultureInfo.InvariantCulture) + ":" + key));
            output.Write(origin.Bytes.AsSpan(value.Start, value.End - value.Start));
        }
        output.WriteByte((byte)'e');
        if (output.Length > Torrent.MaxMetadata) throw new IOException(I18n.Diagnostic("The merged torrent metadata is too large.", "9cfaee7bce96"));
        return output.ToArray();
    }

    internal static bool MatchesHash(byte[] bytes, Bencode info, string profileHash)
    {
        var fields = info.Map;
        var encoded = bytes.AsSpan(info.Start, info.End - info.Start);
        if (IsV1Hash(bytes, info, profileHash)) return true;
        if (fields.GetValueOrDefault("meta version")?.Value is not 2L) return false;
        var v2 = Convert.ToHexStringLower(SHA256.HashData(encoded));
        return profileHash.Length is 40 or 64 && v2.AsSpan(0, profileHash.Length).SequenceEqual(profileHash);
    }

    private static bool IsV1Hash(byte[] bytes, Bencode info, string profileHash) =>
        profileHash.Length == 40 && info.Map.ContainsKey("pieces") &&
        Convert.ToHexStringLower(SHA1.HashData(bytes.AsSpan(info.Start, info.End - info.Start))) == profileHash;

    internal static int[]? SelectedFiles(Dictionary<string, Bencode> row, TorrentFileList files)
    {
        int count = files.Files.Length;
        var skipped = new bool[count];
        if (row.GetValueOrDefault("file_priorities_c") is { } compact)
        {
            var seen = new bool[count];
            foreach (var (key, ranges) in compact.Map)
            {
                if (!long.TryParse(key, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out long priority)) throw InvalidSelection();
                foreach (string range in ranges.Text.Split(','))
                {
                    var bounds = range.Split('-');
                    if (bounds.Length is < 1 or > 2 || !Index(bounds[0], out int first)) throw InvalidSelection();
                    int last = first;
                    if (bounds.Length == 2 && (!Index(bounds[1], out last) || last < first)) throw InvalidSelection();
                    for (int i = first; i <= last; i++)
                    {
                        if (seen[i]) throw InvalidSelection();
                        seen[i] = true;
                        skipped[i] = priority == 0;
                    }
                }
            }
        }
        else if (row.GetValueOrDefault("file_priorities") is { } legacy)
        {
            if (legacy.Items.Count > count) throw InvalidSelection();
            for (int i = 0; i < legacy.Items.Count; i++) skipped[i] = legacy.Items[i].Number == 0;
        }
        var selected = files.Files.Where(file => !skipped[file.Index]).Select(file => file.Index).ToArray();
        if (selected.Length == 0) throw new FormatException(I18n.Diagnostic("In the profile, no file of this torrent is selected for adoption.", "99b7d8a2d301"));
        return selected.Length == count ? null : selected;

        bool Index(string value, out int index) => int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out index) && index < count;
        static FormatException InvalidSelection() => new("The file selection from the profile does not match these torrent metadata.");
    }

    private static string[]? Networks(Dictionary<string, Bencode>? fields) => ProfileList(fields, "networks", 8);

    private static string[]? ProfileList(Dictionary<string, Bencode>? fields, string key, int maximum)
    {
        if (fields?.GetValueOrDefault(key) is not { } value) return null;
        var items = value.Items.Select(item => item.Text).Distinct(StringComparer.OrdinalIgnoreCase).Take(maximum + 1).ToArray();
        if (items.Length > maximum) throw new FormatException(I18n.Diagnostic("The list of network or peer sources in the profile is too large.", "98ed001a85ee"));
        return items;
    }

    private static TorrentPeerSources? PeerSources(Dictionary<string, Bencode>? attributes, Dictionary<string, Bencode> row, bool privateTorrent)
    {
        var enabled = ProfileList(attributes, "peersources", 16) ?? ProfileList(row, "peersources", 16);
        var denied = ProfileList(attributes, "peersourcesdenied", 16) ?? ProfileList(row, "peersourcesdenied", 16);
        if (enabled is null && denied is null) return null;
        return new(Allowed("Tracker"), !privateTorrent && Allowed("DHT"),
            !privateTorrent && Allowed("PeerExchange"), Allowed("Incoming"));

        bool Allowed(string name) => (enabled is null || enabled.Contains(name, StringComparer.OrdinalIgnoreCase)) &&
            !(denied?.Contains(name, StringComparer.OrdinalIgnoreCase) ?? false);
    }

    private static string? Category(string? category)
    {
        if (category is null or "Categories.uncategorized" or "Categories.all" || category.Length > 64 ||
            category.Equals(ContentCategories.All, StringComparison.OrdinalIgnoreCase)) return null;
        return ContentCategories.NormalizeCategory(category);
    }

    private static string? Text(Dictionary<string, Bencode>? fields, string key, int limit = 4096)
    {
        if (fields?.GetValueOrDefault(key) is not { Value: ReadOnlyMemory<byte> bytes } || bytes.Length > limit * 4) return null;
        string value = fields[key].Text.Trim();
        return value.Length is > 0 && value.Length <= limit && !value.Any(char.IsControl) ? value : null;
    }

    private static string? DrivePath(string? path)
    {
        if(OperatingSystem.IsLinux() && OfflineTestGuard.IsSealed && path is {Length: >1 and <=4096}
            && path[0]=='/' && !path.Any(char.IsControl) && !path.Contains('\\') && !path.Contains(':'))
            return LocalShareFiles.ValidateVolumePath(path);
        if (path is not { Length: >= 3 and <= 4096 } || !char.IsAsciiLetter(path[0]) || path[1] != ':' ||
            path[2] is not ('/' or '\\') || path.AsSpan(2).Contains(':') || path.Any(char.IsControl)) return null;
        return Path.GetFullPath(path);
    }

    private static string? TorrentFileName(string? path)
    {
        if (path is null || !path.EndsWith(".torrent", StringComparison.OrdinalIgnoreCase)) return null;
        string name = path.Replace('\\', '/').Split('/').Last();
        return ArchiveExtraction.IsSafeFileName(name) ? name : null;
    }

    private static IEnumerable<string> MetadataCandidates(string directory, string? stored, string? name)
    {
        if (name is null) return [];
        string? original = DrivePath(stored);
        string prefix = Path.EndsInDirectorySeparator(directory) ? directory : directory + Path.DirectorySeparatorChar;
        var candidates = new List<string>();
        if (original?.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) == true) candidates.Add(original);
        candidates.Add(Path.Combine(directory, "torrents", name));
        candidates.Add(Path.Combine(directory, name));
        return candidates.Distinct(StringComparer.OrdinalIgnoreCase);
    }

    private static async Task<byte[]?> TryReadMetadata(string path, CancellationToken token)
    {
        try { return await ReadFile(path, Torrent.MaxMetadata, token); }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
    }

    private static async Task<byte[]> ReadFile(string path, int limit, CancellationToken token)
    {
        var root = Path.GetPathRoot(path)!;
        if (new DriveInfo(root).DriveType is not (DriveType.Fixed or DriveType.Removable or DriveType.Ram or DriveType.CDRom))
            throw new IOException(I18n.Diagnostic("Select a BiglyBT profile from a local disk.", "5ad3c9471d3c"));
        var segments = new Stack<string>();
        for (string? segment = path; segment is not null && !segment.Equals(root, StringComparison.OrdinalIgnoreCase);
            segment = Path.GetDirectoryName(segment))
            segments.Push(segment);
        foreach (string segment in segments)
            if ((File.GetAttributes(segment) & FileAttributes.ReparsePoint) != 0)
                throw new IOException(I18n.Diagnostic("The profile file or its folder is a redirection point.", "20e212d18420"));
        using var input = File.OpenRead(path);
        return await Torrent.ReadBounded(input, limit, token);
    }
}
