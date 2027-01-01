using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.Json;

namespace MultiTunnelDL.Core;

public sealed record DownloadInput(string Value, bool Local = false, string? Kind = null)
{
    internal BrowserDownloadOrigin? BrowserOrigin { get; init; }
    internal FastTrackImportOrigin? FastTrackImport { get; init; }
    internal string? SuggestedName { get; init; }
    internal int[]? SuggestedTorrentFiles { get; init; }
    internal LinkInspectionHandoff? LinkReview { get; init; }
    public bool? AresAllowDiscovery { get; init; }
}
public sealed record DownloadQueueItemReceipt(int Input, string TaskId, string Status, string? RouteId = null)
{
    public int? DuplicateOfInput { get; init; }
}
public sealed record DownloadQueuePreviewItem(int Input, string Status, string? Protocol = null, string? RouteId = null,
    string? ExistingTaskId = null, int? DuplicateOfInput = null, string? Code = null, string? Detail = null)
{
    public string? Package { get; init; }
    public string? Category { get; init; }
    public string? CategoryBasis { get; init; }
    public string? OutputFolder { get; init; }
    public bool? StartPaused { get; init; }
    public string[]? MatchedPackageRules { get; init; }
    public ArchiveTaskPolicy? ArchivePolicy { get; init; }
    public bool? UsenetPar2Repair { get; init; }
}
public sealed record DownloadQueuePreview(DownloadQueuePreviewItem[] Items)
{
    public string? Revision { get; init; }
    public int Ready => Items.Count(item => item.Status == "ready");
    public int Duplicates => Items.Count(item => item.Status == "already-queued");
    public int Blocked => Items.Count(item => item.Status == "blocked");
    public bool CanCommit => Blocked == 0 && Items.Length > 0;
}
public sealed record DownloadQueueLinksInput(string[]? Urls, string? Route = null, string? Package = null, string? NamePattern = null,
    int Priority = 0, int? DownloadLimitKiB = null, DateTimeOffset? NotBefore = null, string? Category = null, string[]? Tags = null,
    string? ExpectedRevision = null, string? OperationId = null);
public sealed record DownloadQueueBatchReceipt(string OperationId, DateTimeOffset SavedAt, string[] Added, int Duplicates,
    DownloadQueueItemReceipt[] Items)
{
    public string? ApprovedRevision { get; init; }
    public bool Replayed { get; init; }
}
internal sealed record DownloadQueueBatchBookmark(string RequestHash, DownloadQueueBatchReceipt Receipt);
public sealed class DownloadQueueOperationConflictException(string operationId)
    : IOException(I18n.Diagnostic("This stack identifier belongs to a different selection.", "5e77917a103f"))
{
    public string OperationId { get; } = operationId;
}
public sealed class DownloadQueueRevisionException(string? currentRevision)
    : IOException(I18n.Diagnostic("The batch selection, route or package rule has changed since the preview.", "3ded4ea99b25"))
{
    public string? CurrentRevision { get; } = currentRevision;
}
public interface IDownloadQueueSelectionProblem
{
    int Input { get; }
    string Code { get; }
    string Detail { get; }
}
public sealed class DownloadQueueSelectionException(int input, string code, string message)
    : FormatException($"{I18n.Diagnostic("Entry", "a5ce7b5d4230")} {input}: {message}"), IDownloadQueueSelectionProblem
{
    public int Input { get; } = input;
    public string Code { get; } = code;
    public string Detail { get; } = message;
}
public sealed class DownloadQueueRouteException(int input, string code, string message)
    : IOException($"{I18n.Diagnostic("Entry", "a5ce7b5d4230")} {input}: {message}"), IDownloadQueueSelectionProblem
{
    public int Input { get; } = input;
    public string Code { get; } = code;
    public string Detail { get; } = message;
}
public sealed record DownloadPreviewFacts(string RouteId, string Name, long? Length, string Status)
{
    public string? DashRevision { get; init; }
    public string? HlsRevision { get; init; }
}
public sealed class DownloadDraft
{
    private readonly string inputKey;
    internal DownloadDraft(DownloadItem job, string key) => (Job, inputKey) = (job, key);
    internal DownloadItem Job { get; }
    internal string Key => Job.Plugin?.SelectionKey is { } plugin ? "extension:" + plugin :
        Kind == "dash" ? Dash.Key(inputKey, Job.DashOutput, Job.DashLanguage, Job.DashPeriod, Job.DashAllPeriods,Job.DashAudioSelection) :
        Kind == "hls" ? Hls.Key(inputKey, Job.HlsAudioLanguage, Job.HlsAudioName,Job.HlsSubtitleLanguage,Job.HlsSubtitleName) : inputKey;
    public string? HlsAudioLanguage => Job.HlsAudioLanguage;
    public string? HlsAudioName => Job.HlsAudioName;
    public string? HlsSubtitleLanguage=>Job.HlsSubtitleLanguage;
    public string? HlsSubtitleName=>Job.HlsSubtitleName;
    public void SetHlsAudioLanguage(string? language, string? name = null)
    {
        if (Kind != "hls") throw new FormatException(I18n.Diagnostic("The tone language applies to an HLS playlist.", "ef8f3f93a0a0"));
        Job.HlsAudioLanguage = Hls.AudioLanguage(language);
        Job.HlsAudioName = Hls.AudioName(name);
        Job.HlsSubtitleLanguage=Job.HlsSubtitleName=null;
        Job.HlsExpectedRevision = null;
        PreviewFacts = null;
    }
    public void SetHlsSubtitle(string? language,string? name)
    {
        if(Kind!="hls")throw new FormatException(I18n.Diagnostic("The subtitle track belongs to an HLS playlist.", "c9d54315ca3b"));
        Job.HlsSubtitleLanguage=Hls.AudioLanguage(language);
        Job.HlsSubtitleName=Hls.AudioName(name);
        if(Job.HlsSubtitleLanguage!=null || Job.HlsSubtitleName!=null)Job.HlsAudioLanguage=Job.HlsAudioName=null;
        Job.HlsExpectedRevision=null;PreviewFacts=null;
    }
    public string? DashOutput => Job.DashOutput;
    public string? DashLanguage => Job.DashLanguage;
    public string? DashAudioSelection=>Job.DashAudioSelection;
    public int? DashPeriod => Job.DashPeriod;
    public bool DashAllPeriods => Job.DashAllPeriods;
    public void SetDashOutput(string? output, string? language = null, int? period = null, bool allPeriods = false,string? audioSelection=null)
    {
        if (Job.Kind != "dash") throw new FormatException(I18n.Diagnostic("The track selection is only valid for DASH orders.", "7e1ccbab52d8"));
        var selectedOutput=Dash.Output(output);
        var selectedLanguage=Dash.Language(language);
        var selectedPeriod=Dash.SelectedPeriod(period,allPeriods);
        var selectedAudio=Dash.AudioSelection(audioSelection);
        if(selectedOutput=="subtitle" && selectedAudio!=null)
            throw new FormatException(I18n.Diagnostic("A DASH audio track is part of the image/sound or audio output.", "acd20404b61d"));
        (Job.DashOutput,Job.DashLanguage,Job.DashPeriod,Job.DashAllPeriods,Job.DashAudioSelection)=
            (selectedOutput,selectedLanguage,selectedPeriod,allPeriods,selectedAudio);
        Job.DashExpectedRevision = null;
        PreviewFacts = null;
    }
    internal PreparedIntakeLink? Prepared { get; set; }
    internal LinkInspectionHandoff? LinkReview { get; init; }
    internal int? ImportedGroup { get; set; }
    internal DownloadBatchOptions? ImportedOptions { get; set; }
    internal bool ImportedOptionsOverrideRules { get; set; }
    internal string? ImportedFilePassword { get; set; }
    internal string[] ImportedArchivePasswords { get; set; } = [];
    internal TorrentFileSelection? TorrentSelection { get; private set; }
    internal DownloadPreviewFacts? PreviewFacts { get; private set; }
    public string Link => Job.Url;
    public BrowserDownloadOrigin? BrowserOrigin => Job.BrowserOrigin;
    public string? ExpectedChecksum => Job.ExpectedChecksum;
    public string Kind => Job.Kind;
    public string Category => Job.ContentCategory ?? ContentCategories.FromFileName(PreviewFacts?.Name ?? FileName);
    public string CategoryBasis => Engine.DescribeCategoryBasis(Job, Category);
    public string[] Tags => Job.ContentTags?.ToArray() ?? [];
    public SearchMedia? Media => Job.SearchDetails?.Copy();
    public UsenetNzbManifest? NzbManifest => Job.NzbManifest;
    public NzbMetadataAcquisition? NzbMetadata => Job.NzbMetadata?.Copy();
    public IndexerNzbReview? NzbReview => IndexerNzbApproval?.Review;
    public DateTimeOffset? NzbReviewExpiresAt => IndexerNzbApproval?.ExpiresAt;
    internal IndexerNzbApproval? IndexerNzbApproval { get; set; }

    // Only an independently fetched, byte-identical desktop preview may renew the
    // evidence. Never extend a held CLI/API token or replace a user's edited draft.
    public void RenewIndexerPreview(DownloadDraft fresh)
    {
        if (IndexerNzbApproval is not { Review:null } previous || fresh.IndexerNzbApproval is not { Review:null } next ||
            previous.Provider != next.Provider || previous.RouteRevision != next.RouteRevision ||
            Job.NzbMetadata is not {} old || fresh.Job.NzbMetadata is not {} acquired ||
            old.RouteId != acquired.RouteId || old.Source != acquired.Source || old.Host != acquired.Host ||
            old.ResponseHost != acquired.ResponseHost || acquired.ReusedReview || next.ExpiresAt <= previous.ExpiresAt ||
            next.ExpiresAt <= DateTimeOffset.UtcNow || Kind != "usenet" || fresh.Kind != "usenet" ||
            Job.NzbData == null || Job.NzbData != fresh.Job.NzbData || Job.NzbManifest != fresh.Job.NzbManifest)
            throw new IndexerNzbReviewException("nzb_review_selection_changed",
                "File, indexer or route deviate or the preview is outdated. Check hits in search again.");
        Job.NzbMetadata = acquired.Copy();
        IndexerNzbApproval = next;
    }

    public void SetClassification(string? category, IEnumerable<string>? tags)
    {
        var normalizedCategory = category is null ? null : ContentCategories.NormalizeCategory(category);
        var normalizedTags = tags is null ? null : ContentCategories.NormalizeTags(tags);
        if (normalizedCategory is not null) (Job.ContentCategory, Job.ContentCategoryBasis) = (normalizedCategory, "manual");
        if (normalizedTags is not null) Job.ContentTags = normalizedTags;
    }

    internal void SetInferredCategory(string category, string basis) =>
        (Job.ContentCategory, Job.ContentCategoryBasis) = (ContentCategories.NormalizeCategory(category), basis);

    public bool HasImportedFilePassword => ImportedFilePassword is not null;
    public string[] ArchivePasswords() => [.. ImportedArchivePasswords];
    public void SetArchivePasswords(IEnumerable<string> values) => ImportedArchivePasswords = Engine.ValidArchivePasswords(values);
    public string Hoster => Job.Host switch { "bittorrent" => "BitTorrent", "bittorrent.i2p" => "BitTorrent · I2P", "usenet" => "Usenet", _ => Job.Host };
    public string FileName => Job.NzbData is not null || Job.TorrentData is not null ? Job.Url :
        Job.Url.StartsWith("magnet:", StringComparison.OrdinalIgnoreCase) ? Torrent.DisplayName(Job.Url) : Engine.TaskName(Job);

    public TorrentFileList? LocalTorrentFiles() => Job.TorrentData is string data
        ? Torrent.LocalMetadata(Convert.FromBase64String(data), Job.TorrentPreferV2 || Torrent.PrefersV2(Job.Url)).FileList : null;

    public void SetPreviewFacts(string routeId, IntakeFileCheck? result) => PreviewFacts = result is null ? null :
        new(routeId, result.Name, result.Length, result.Status) { DashRevision = result.Media?.Revision, HlsRevision = result.Hls?.Revision };

    public int[] SelectedTorrentFiles(TorrentFileList list) => TorrentSelection is { } selection && selection.InfoHash == list.InfoHash
        ? [.. selection.Indices] : list.Files.Select(file => file.Index).ToArray();

    internal void SetSuggestedTorrentFiles(string magnet, int[] indices) =>
        TorrentSelection = new(Torrent.MagnetId(magnet).ToUpperInvariant(), [.. indices]);

    public void SelectTorrentFiles(TorrentFileList list, IEnumerable<int> files)
    {
        var indices = files.Distinct().Order().ToArray();
        if (Kind is not ("torrent" or Engine.I2pTorrentKind) || indices.Length == 0 || indices.Any(index => index < 0 || index >= list.Files.Length))
            throw new FormatException(I18n.Diagnostic("Select at least one valid torrent file.", "66196382314b"));
        TorrentSelection = new(list.InfoHash, indices);
    }
}
internal sealed record PreparedIntakeLink(string Route, Account Account, Uri Target, RemoteFileStatus File, DateTimeOffset At);
public sealed record IntakeRoute(string Id, string Name, string? Exit, string? Account, bool Offline = false, bool Slow = false, bool InUse = false,
    RouteUsage? Usage = null, string? AccountProvider = null, RouteServiceProbe? Capability = null);
public sealed record IntakeRow(IntakeRoute[] Routes, string? SuggestedRoute, string Note);
public sealed record IntakeCheck(double? LatencyMs, double? BytesPerSecond, string? Exit, string Service);
public sealed record SearchTransferInput(string? Kind, string? Link, string? Source, string? Route = null,
    string? Category = null, string[]? Tags = null, AudioMetadataUpdate? Audio = null)
{
    public string[]? AlternateLinks { get; init; }
    public bool InspectNzb { get; init; }
    public string? ExpectedNzbSha256 { get; init; }
    public string? NzbReviewId { get; init; }
}
public sealed record SearchDownloadPlan(string FileName, string Protocol, string Category, string Source,
    IntakeRoute[] Routes, string? SuggestedRoute, string Note)
{
    public string[] Tags { get; init; } = [];
    public SearchMedia? Media { get; init; }
    public PackageRuleMatch? Package { get; init; }
    public GnutellaCandidate[]? GnutellaCandidates { get; init; }
    public UsenetNzbManifest? NzbManifest { get; init; }
    public NzbMetadataAcquisition? NzbMetadata { get; init; }
    public IndexerNzbReview? NzbReview { get; init; }
    public SearchRunOrigin? SearchRunOrigin { get; init; }
}

public sealed partial class Engine
{
    public static bool LooksLikePlaylist(string text) => PlaylistReader.LooksLike(text);
    public static PlaylistSummary PreviewPlaylist(string text, string? origin = null, bool home = false)
        => PlaylistReader.Parse(text, origin, home).Summary();

    public static string DecodePlaylist(byte[] bytes)
    {
        if (bytes.Length > PlaylistReader.Bytes) throw new FormatException(I18n.Diagnostic("The list is larger than 512 KiB.", "584990ae7dda"));
        try { return new System.Text.UTF8Encoding(false,true).GetString(bytes).TrimStart('\uFEFF'); }
        catch (System.Text.DecoderFallbackException) { throw new FormatException(I18n.Diagnostic("Save the channel list as UTF-8.", "84e69dd27643")); }
    }

    private readonly Queue<DownloadInput> browserIntake = new();
    public bool AcceptBrowserIntake { get; set; }

    public object StageBrowserLink(string link, string? kind) => StageBrowserDownloads([new(link, Kind: kind)]);

    public object StageDownloadUri(string input) => StageExternalDownloads(ParseDownloadUri(input));
    public object StageShellInput(string input) => StageIntake([ParseShellInput(input)]);

    public static IReadOnlyList<string> ShellFileTypes { get; } =
        Array.AsReadOnly(new[] { ".torrent", ".nzb", ".nzb.gz", ".crawljob", ".dlc", ".metalink", ".meta4", ".btsearch", ".emulecollection" });

    public static bool IsShellFile(string path) =>
        ShellFileTypes.Any(extension => path.EndsWith(extension, StringComparison.OrdinalIgnoreCase));

    public static DownloadInput ParseShellInput(string input)
    {
        if (input.StartsWith("magnet:?", StringComparison.OrdinalIgnoreCase))
        {
            if (input.Length > 16384) throw new FormatException(I18n.Diagnostic("The magnet link is too long.", "000cecefaebf"));
            var draft = new DownloadInput(input);
            ValidateExternalDownload(draft);
            return draft;
        }
        if (input.Length > 4096 || input.Any(char.IsControl) || !IsShellFile(input) ||
            !Path.IsPathFullyQualified(input) || input.StartsWith(@"\\", StringComparison.Ordinal) ||
            input.StartsWith("//", StringComparison.Ordinal))
            throw new FormatException(I18n.Diagnostic("A supported local file or a magnet link is expected.", "c44bf14a0038"));
        return new(Path.GetFullPath(input), Local: true);
    }

    public object StageBrowserBatch(string json)
    {
        if (json.Length > 56000) throw new FormatException(I18n.Diagnostic("The browser selection is too large.", "a52621479e19"));
        var drafts = System.Text.Json.JsonSerializer.Deserialize<DownloadInput[]>(json, Storage.Json);
        if (drafts is not { Length: > 0 and <= 35 } || drafts.Any(draft => draft is null || draft.Local || string.IsNullOrWhiteSpace(draft.Value)))
            throw new FormatException(I18n.Diagnostic("Select one to 35 valid browser addresses.", "19349917817f"));
        return StageBrowserDownloads(drafts);
    }

    private object StageBrowserDownloads(DownloadInput[] inputs)
    {
        var stampedAt = DateTimeOffset.UtcNow;
        return StageExternalDownloads(inputs.Select(input => input with
        {
            BrowserOrigin = new("manual",
                Uri.TryCreate(input.Value, UriKind.Absolute, out var address) && address.HostNameType == UriHostNameType.Dns
                    ? address.IdnHost.TrimEnd('.') : null, stampedAt)
        }).ToArray());
    }

    public static DownloadInput[] ParseDownloadUri(string input)
    {
        if (input.Length > 16384 || input.Any(char.IsControl) ||
            !Uri.TryCreate(input, UriKind.Absolute, out var address) || address.UserInfo.Length != 0 ||
            address.Port != -1 || address.Fragment.Length != 0)
            throw new FormatException(I18n.Diagnostic("Invalid download delivery.", "e9a8683cb025"));
        var parameters = address.Query.TrimStart('?').Split('&');
        var drafts = address.Scheme switch
        {
            "multitunneldl" when address.Host == "add" && address.AbsolutePath is "" or "/" =>
                ParseNativeDownloadParameters(parameters),
            "gopeed" when address.Host.Length == 0 && address.AbsolutePath == "/create" =>
                [ParseGopeedDownloadParameters(parameters)],
            _ => throw new FormatException("Erwartet wird multitunneldl://add oder gopeed:///create.")
        };
        foreach (var draft in drafts) ValidateExternalDownload(draft);
        return drafts;
    }

    private static DownloadInput[] ParseNativeDownloadParameters(string[] parameters)
    {
        if (parameters.Length is < 1 or > 100 || parameters.Any(parameter => !parameter.StartsWith("url=", StringComparison.Ordinal)))
            throw new FormatException(I18n.Diagnostic("One to 100 URL parameters are expected.", "9ba47faafae1"));
        return parameters.Select(parameter => new DownloadInput(Uri.UnescapeDataString(parameter[4..]))).ToArray();
    }

    private static DownloadInput ParseGopeedDownloadParameters(string[] parameters)
    {
        if (parameters is not [var value] || !value.StartsWith("params=", StringComparison.Ordinal))
            throw new FormatException(I18n.Diagnostic("The Gopeed-Link requires a params parameter.", "531e6b6c0921"));
        try
        {
            var encoded = Uri.UnescapeDataString(value[7..]).Replace('-', '+').Replace('_', '/');
            encoded = encoded.PadRight((encoded.Length + 3) / 4 * 4, '=');
            using var document = JsonDocument.Parse(Convert.FromBase64String(encoded),
                new JsonDocumentOptions { MaxDepth = 12 });
            var root = document.RootElement;
            if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("req", out var request) &&
                request.ValueKind == JsonValueKind.Object && request.TryGetProperty("url", out var url) &&
                url.ValueKind == JsonValueKind.String && url.GetString() is { Length: > 0 } link)
            {
                var input = new DownloadInput(link);
                if (!root.TryGetProperty("opts", out var opts) || opts.ValueKind is JsonValueKind.Null) return input;
                if (opts.ValueKind != JsonValueKind.Object) throw new FormatException(I18n.Diagnostic("Gopeed opts must be an object.", "f954fbdcff86"));
                if (opts.TryGetProperty("name", out var label) && label.ValueKind == JsonValueKind.String && label.GetString() is { Length: > 0 } name)
                {
                    if (name.Length > 180 || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || name.IndexOfAny(['{', '}']) >= 0)
                        throw new FormatException(I18n.Diagnostic("The Gopeed filename contains invalid characters.", "6f4aaa63c4bd"));
                    input = input with { SuggestedName = SanitizeFileName(name) };
                }
                if (opts.TryGetProperty("selectFiles", out var order) && order.ValueKind != JsonValueKind.Null)
                {
                    if (order.ValueKind != JsonValueKind.Array || order.GetArrayLength() > 2000)
                        throw new FormatException(I18n.Diagnostic("Gopeed selectFiles must be a list of up to 2000 file numbers.", "f941c4e2b7f7"));
                    if (link.StartsWith("magnet:?", StringComparison.OrdinalIgnoreCase))
                    {
                        var selection = order.EnumerateArray().Select(item => item.ValueKind == JsonValueKind.Number &&
                            item.TryGetInt32(out int index) && index is >= 0 and < 2000
                            ? index : throw new FormatException(I18n.Diagnostic("Gopeed selectFiles contains an invalid file number.", "0e2349420479"))).Distinct().Order().ToArray();
                        if (selection.Length > 0) input = input with { SuggestedTorrentFiles = selection };
                    }
                }
                return input;
            }
        }
        catch (JsonException) { throw new FormatException(I18n.Diagnostic("The Gopeed link contains invalid JSON.", "febc08b8e906")); }
        throw new FormatException(I18n.Diagnostic("In the Gopeed link, req.url is missing.", "bba4058f374c"));
    }

    private object StageExternalDownloads(DownloadInput[] drafts)
    {
        foreach (var draft in drafts) ValidateExternalDownload(draft);
        return StageIntake(drafts);
    }

    private sealed record IntakeStagingResult(bool Staged, bool RequiresRouteSelection, int Added);

    private IntakeStagingResult StageIntake(DownloadInput[] drafts)
    {
        lock (gate)
        {
            if (!AcceptBrowserIntake) throw new IOException(I18n.Diagnostic("Open MultiTunnelDL to select the connection for browser download.", "ccb4d1d3acb9"));
            var known = browserIntake.Select(item => item.Value).ToHashSet(StringComparer.Ordinal);
            var added = drafts.Where(item => known.Add(item.Value)).ToArray();
            if (browserIntake.Count + added.Length > 500) throw new IOException(I18n.Diagnostic("The list of open download links is full.", "ec8116294273"));
            foreach (var item in added) browserIntake.Enqueue(item);
            return new(Staged: true, RequiresRouteSelection: true, Added: added.Length);
        }
    }

    private static void ValidateExternalDownload(DownloadInput draft)
    {
        if (draft.Value.Any(char.IsControl)) throw new FormatException(I18n.Diagnostic("The download address contains invalid characters.", "519fed90add1"));
        _ = ParseDownloadLink(draft.Value);
        if (draft.Kind is not (null or "torrent" or "nzb" or "hls" or "dash" or "ed2k" or "gnutella" or "ares" or "fasttrack"))
            throw new FormatException(I18n.Diagnostic("Unknown browser file type.", "131ddcf3f2c7"));
    }

    public DownloadInput[] TakeBrowserIntake()
    {
        lock (gate)
        {
            var items = browserIntake.ToArray();
            browserIntake.Clear();
            return items;
        }
    }

    public async Task<DownloadDraft[]> PrepareDownloads(IEnumerable<DownloadInput> inputs, CancellationToken token)
    {
        var list = inputs.Take(501).ToArray();
        if (list.Length is < 1 or > 500) throw new FormatException(I18n.Diagnostic("A stack can contain 1 to 500 entries.", "1480d8b70b7a"));
        List<DownloadDraft> drafts = [];
        foreach (var input in list)
            drafts.Add(await PrepareDownload(input, token));
        return drafts.DistinctBy(draft => draft.Key, StringComparer.Ordinal).ToArray();
    }

    private static async Task<DownloadDraft> PrepareDownload(DownloadInput input, CancellationToken token)
    {
        if (!input.Local)
        {
            var (url, host, detected, key) = ParseDownloadLink(input.Value);
            var kind = detected == I2pTorrentKind && input.Kind == "torrent" ? detected : input.Kind ?? detected;
            if (kind is not ("http" or "torrent" or I2pTorrentKind or "hls" or "dash" or "nzb" or "ftp" or "youtube" or "ed2k" or "gnutella" or "ares" or "fasttrack") ||
                kind != detected && (kind is I2pTorrentKind or "ed2k" or "gnutella" or "ares" or "fasttrack" ||
                    detected is I2pTorrentKind or "ed2k" or "gnutella" or "ares" or "fasttrack"))
                throw new FormatException(I18n.Diagnostic("Unknown download type.", "457bfea70e7f"));
            if (kind == "nzb" && !IsOnion(host)) kind = "usenet";
            var draft = new DownloadDraft(new(Guid.NewGuid().ToString("N")[..12], url, host)
            {
                Kind = kind, BrowserOrigin = input.BrowserOrigin, FastTrackImport = input.FastTrackImport,
                AresAllowDiscovery = kind == "ares" ? input.AresAllowDiscovery : null,
                BatchDistinctExit = kind != "fasttrack" && kind != I2pTorrentKind, TorrentDiscovery = kind == "torrent" ? Torrent.Discovery(url) : null
            }, key) { LinkReview = input.LinkReview };
            if (input.SuggestedName is not null) draft.ImportedOptions = new(NamePattern: input.SuggestedName);
            if (input.SuggestedTorrentFiles is { Length: > 0 } selection && kind == "torrent")
                draft.SetSuggestedTorrentFiles(url, selection);
            return draft;
        }
        var extension = Path.GetExtension(input.Value).ToLowerInvariant();
        bool torrent = extension == ".torrent";
        if (!torrent && !Usenet.IsNzbName(input.Value))
            throw new FormatException(I18n.Diagnostic("A torrent or NZB metadata file is expected.", "15270dc723b5"));
        using var file = File.OpenRead(input.Value);
        var data = torrent ? await Torrent.ReadBounded(file, Torrent.MaxMetadata, token) : await Usenet.ReadNzbPayload(file, token);
        var name = Path.GetFileName(input.Value);
        return PrepareMetadata(data, torrent ? name : Usenet.UncompressedName(name), torrent);
    }

    public async Task<DownloadDraft[]> PrepareSearchHit(SearchHit hit, CancellationToken token, bool fromDirectSource = false, bool inspectNzb = false,
        bool holdNzbReview = false, string? nzbReviewId = null, string? expectedNzbSha256 = null, bool? aresAllowDiscovery = null)
    {
        if (hit.Kind == "ares")
            hit = hit with { Link = MergeAresLinks(hit.Link, hit.Sources()) };
        if (hit.Kind == "fasttrack")
            hit = hit with { Link = MergeFastTrackLinks(hit.Link, hit.Sources()) };
        if (inspectNzb && hit.Kind != "nzb") throw new FormatException(I18n.Diagnostic("Select an NZB hit for the content preview.", "3bf8d300bcee"));
        var drafts = inspectNzb
            ? await PrepareReviewedIndexerNzb(hit.Link, hit.Source, token, expectedNzbSha256, hit.Title, holdNzbReview, nzbReviewId)
            : fromDirectSource || hit.DirectIntake || hit.Kind == "ed2k"
                ? await PrepareDownloads([new(hit.Link, Kind: hit.Kind)], token)
                : await PrepareSearchDownload(hit.Kind, hit.Link, hit.Source, token);
        var alternates = hit.Kind == "gnutella" ? Gnutella.FileAlternates(Gnutella.Parse(hit.Link),
            (hit.OtherSources ?? []).Where(source => source.Kind == "gnutella").Select(source => source.Link), requireMatch: false) : [];
        Dictionary<string, GnutellaSearchReceipt>? discovered = null;
        if (hit.Kind == "gnutella")
        {
            var chosen = Gnutella.Parse(hit.Link).Link;
            var links = alternates.Select(source => source.Link).Append(chosen).ToHashSet(StringComparer.Ordinal);
            discovered = hit.Sources().Where(source => source.Kind == "gnutella" && source.GnutellaDiscovery is not null && links.Contains(source.Link))
                .DistinctBy(source => source.Link).ToDictionary(source => source.Link, source => CopyGnutellaDiscovery(source.GnutellaDiscovery)!, StringComparer.Ordinal);
        }
        var media = hit.MediaDetails();
        foreach (var draft in drafts)
        {
            draft.Job.SearchSource = hit.Source;
            if (draft.Kind == "ares") draft.Job.AresAllowDiscovery = aresAllowDiscovery;
            if (alternates.Length > 0) draft.Job.GnutellaAlternates = alternates.Select(source => source.Link).ToArray();
            if (discovered is { Count: > 0 }) draft.Job.GnutellaDiscoveries = discovered;
            if (hit.ContentCategory is not null) draft.SetInferredCategory(hit.Category, "search-result");
            else if (draft.Job.ContentCategory is null && hit.Category != ContentCategories.Unknown)
                draft.SetInferredCategory(hit.Category, "search-title");
            if (media.HasDetails) draft.Job.SearchDetails = media.Copy();
        }
        return drafts;
    }

    public async Task<DownloadDraft[]> PrepareSearchDownload(string kind, string link, string source, CancellationToken token)
    {
        link = AutomationSearchLinks.Resolve(link, source, kind);
        if (kind is "gnutella" or "ed2k" or "ares" or "fasttrack")
            return await PrepareDownloads([new(link, Kind: kind)], token);
        if (kind is not ("torrent" or "nzb" or "http")) throw new FormatException(I18n.Diagnostic("The hit is not a download.", "90b0ecc3c9ae"));
        var service = GetService(source);
        if (!Services.SearchKinds.Contains(service.Kind) && service.Kind is not ("torrent-wiki" or "torrent-directory"))
            throw new FormatException(I18n.Diagnostic("Service is not a search provider.", "4583f301366c"));
        if (link.StartsWith("magnet:", StringComparison.OrdinalIgnoreCase))
            return await PrepareDownloads([new(link)], token);
        var uri = WebUrl(link);
        if (!Services.Local(uri)) return await PrepareDownloads([new(link, Kind: kind)], token);
        RequireLocalSource(uri, service);
        if (kind is not ("torrent" or "nzb"))
            throw new FormatException(I18n.Diagnostic("Local search results must contain torrent or NZB metadata.", "043279d7ed4b"));
        string name = Path.GetFileName(uri.AbsolutePath);
        if (kind == "torrent")
        {
            var torrent = await ThroughService(uri, (http, _, ct) => Services.Get(http, uri, ct), token);
            return [PrepareMetadata(torrent, name, torrent: true)];
        }
        var (data, metadata) = await AcquireLinkedNzb(uri, service.Name, token);
        var draft = PrepareMetadata(data, Usenet.UncompressedName(name), torrent: false);
        draft.Job.NzbMetadata = metadata;
        return [draft];
    }

    public Task<SearchDownloadPlan[]> PlanSearchDownload(string kind, string link, string source, string? category, CancellationToken token) =>
    PlanSearchDownload(new(kind, link, source, Category: category), token);

    public async Task<SearchDownloadPlan[]> PlanSearchDownload(SearchTransferInput input, CancellationToken token)
    {
        if (input.Route is not null) throw new FormatException(I18n.Diagnostic("The preview lists routes to choose from.", "f8ff7a34a696"));
        var drafts = await PrepareSearchTransfer(input, token, holdNzbReview: true);
        return DescribeSearchDownloadPlan(drafts);
    }

    private SearchDownloadPlan[] DescribeSearchDownloadPlan(DownloadDraft[] drafts) =>
        drafts.Zip(PlanDownloads(drafts), (draft, plan) => new SearchDownloadPlan(draft.FileName, draft.Kind,
            draft.Category, draft.Job.SearchSource!, plan.Routes.Where(route => route.Id != DirectRoute).ToArray(), plan.SuggestedRoute, plan.Note)
        {
            Tags = draft.Tags, Media = draft.Media, Package = PreviewPackageRule(draft, new(StartPaused: true), plan.SuggestedRoute),
            GnutellaCandidates = DescribeGnutellaCandidates(draft.Job),
            NzbManifest = draft.NzbManifest, NzbMetadata = draft.NzbMetadata, NzbReview = draft.NzbReview, SearchRunOrigin = draft.Job.SearchRunOrigin
        }).ToArray();

    public Task<object> QueueSearchDownload(string kind, string link, string source, string route, string? category, CancellationToken token) =>
        QueueSearchDownload(new(kind, link, source, route, category), token);

    public async Task<object> QueueSearchDownload(SearchTransferInput input, CancellationToken token)
    {
        string route = RequireSearchQueueRoute(input.Route);
        var drafts = await PrepareSearchTransfer(input, token);
        return QueueSearchDrafts(drafts, route, token);
    }

    private static string RequireSearchQueueRoute(string? route) => !string.IsNullOrWhiteSpace(route) && route != DirectRoute ? route :
        throw new FormatException(I18n.Diagnostic("Choose a protected route or car.", "347f5b987b4a"));

    private object QueueSearchDrafts(DownloadDraft[] drafts, string route, CancellationToken token)
    {
        var selection = route == "auto" ? PlanDownloads(drafts).Select(item => item.SuggestedRoute).ToArray()
            : Enumerable.Repeat<string?>(route, drafts.Length).ToArray();
        token.ThrowIfCancellationRequested();
        return QueuePreparedDownloads(drafts, selection, new(StartPaused: true));
    }

    private async Task<DownloadDraft[]> PrepareSearchTransfer(SearchTransferInput input, CancellationToken token, bool holdNzbReview = false)
    {
        if (string.IsNullOrWhiteSpace(input.Kind) || string.IsNullOrWhiteSpace(input.Link) || string.IsNullOrWhiteSpace(input.Source))
            throw new FormatException(I18n.Diagnostic("Enter the child, link and source of the search hit.", "0669b7be3cfc"));
        var category = input.Category is null ? null : ContentCategories.NormalizeCategory(input.Category);
        var tags = input.Tags is null ? null : ContentCategories.NormalizeTags(input.Tags);
        if (input.Audio is { } audio) _ = ApplyAudioMetadata(new(), audio);
        string[]? alternates = null;
        if (input.AlternateLinks is { Length: > 0 } links)
        {
            if (input.Kind != "gnutella" || links.Length > Gnutella.MaximumSavedAlternates ||
                links.Any(link => string.IsNullOrWhiteSpace(link)))
                throw new FormatException(I18n.Diagnostic("Up to eight Gnutella replacement sources are possible for the same file.", "7b73d3460bfe"));
            var selected = Gnutella.Parse(input.Link);
            alternates = Gnutella.FileAlternates(selected, links, requireMatch: true).Select(source => source.Link).ToArray();
        }
        bool inspectNzb = input.InspectNzb || input.ExpectedNzbSha256 is not null || input.NzbReviewId is not null;
        if (inspectNzb && input.Kind != "nzb") throw new FormatException(I18n.Diagnostic("The NZB content check is only applicable to NZB hits.", "badc8ea94695"));
        var drafts = inspectNzb
            ? await PrepareReviewedIndexerNzb(input.Link, input.Source, token, input.ExpectedNzbSha256, hold: holdNzbReview, reviewId: input.NzbReviewId)
            : await PrepareSearchDownload(input.Kind, input.Link, input.Source, token);
        foreach (var draft in drafts)
        {
            draft.Job.SearchSource = input.Source;
            if (alternates is { Length: > 0 }) draft.Job.GnutellaAlternates = [.. alternates];
            if (category is not null || tags is not null) draft.SetClassification(category, tags);
            var media = SearchMedia.FromRelease(draft.FileName);
            if (input.Audio is { } update) media = ApplyAudioMetadata(media, update);
            if (media.HasDetails) draft.Job.SearchDetails = media;
        }
        return drafts;
    }

    private static DownloadDraft PrepareMetadata(byte[] data, string name, bool torrent, bool forceI2p = false,
        bool preferV2 = false)
    {
        if (data.Length > (torrent ? Torrent.MaxMetadata : Usenet.MaxNzb)) throw new IOException(I18n.Diagnostic("Metadata file is too big.", "7d0f2bdbc76a"));
        bool overlay = torrent && (forceI2p || Torrent.IsI2pOnly(data));
        if (overlay) Torrent.ValidateI2pMetadata(data);
        TorrentDiscoveryRoute? methods = torrent && !overlay ? Torrent.Discovery(data) : null;
        var nzb = torrent ? null : Usenet.Inspect(data);
        var digest = Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();
        var encoded = Convert.ToBase64String(data);
        var id = torrent ? Guid.NewGuid().ToString("N")[..12] : digest[..12];
        string kind = overlay ? I2pTorrentKind : torrent ? "torrent" : "usenet";
        return new(new(id, SanitizeFileName(name), overlay ? "bittorrent.i2p" : torrent ? "bittorrent" : "usenet")
        {
            Kind = kind, BatchDistinctExit = !overlay,
            TorrentData = torrent ? encoded : null, NzbData = torrent ? null : encoded, TorrentPreferV2 = torrent && preferV2,
            NzbManifest = nzb, ContentCategory = nzb?.Category, ContentCategoryBasis = nzb?.Category is null ? null : "nzb-manifest",
            TorrentNeedsUdp = methods is { } paths && Torrent.RequiresUdp(paths), TorrentDiscovery = methods
        }, (overlay ? ".torrent-i2p" : torrent ? ".torrent" : ".nzb") + digest + (torrent && preferV2 ? ":v2" : ""));
    }

    public IntakeRow[] PlanDownloads(DownloadDraft[] drafts) => PlanDownloads(drafts, false);

    public IntakeRow[] PlanDownloads(DownloadDraft[] drafts, bool adaptive)
    {
        lock (gate)
        {
            var routes = IntakeRoutes(drafts.Select(draft => draft.Job).ToArray());
            var profilesById = routes.ToDictionary(profile => profile.Id, StringComparer.Ordinal);
            var common = CommonIntakeAccount(drafts, routes);
            var slots = Math.Max(0, state.Settings.Parallel - running.Count);
            Dictionary<string, List<Profile>> assigned = new(StringComparer.OrdinalIgnoreCase);
            return drafts.Select(draft =>
            {
                var job = draft.Job with { AdaptiveRouting = adaptive && AdaptiveGuest(draft.Job) };
                var options = IntakeOptionsWithStatus(job, routes, common);
                if (draft.LinkReview?.RouteId is { } reviewed && reviewed != "local")
                {
                    var pinned = options.Where(option => option.Id == reviewed).ToArray();
                    return new IntakeRow(pinned, pinned.FirstOrDefault()?.Id, "Route from the link check");
                }
                var available = options.Where(option => option.Id != DirectRoute && !option.Offline)
                    .ToDictionary(option => option.Id, StringComparer.Ordinal);
                var preferred = available.Values.FirstOrDefault(option => option.Account is not null);
                if (preferred is null && AdaptiveTask(job))
                    return new IntakeRow(options, null, "Output is selected at start based on the use of the hoster");
                var candidates = available.Keys.Select(id => profilesById[id]);
                var tunnels = PreferIndependentDownloadExits(candidates)
                    .OfType<Profile>().Select(profile => available[profile.Id]).ToArray();
                if (preferred is not null || !SeparateExitNeeded(job))
                    return new IntakeRow(options, (preferred ?? tunnels.FirstOrDefault())?.Id, options.Length == 0 ? "No compatible route" : "");
                var host = UsageHostFor(job);
                if (!assigned.TryGetValue(host, out var siblings)) assigned.Add(host, siblings = []);
                var selected = slots == 0 ? null : tunnels.FirstOrDefault(option =>
                {
                    var profile = routes.First(item => item.Id == option.Id);
                    var limit = DispatchLimit(job, null).Limit;
                    return limit == 1
                        ? HasDistinctFreeExit(host, profile) && siblings.All(sibling => SeparateExit(profile, sibling))
                        : UsedOnRoute(host, profile) + siblings.Count(sibling => !SeparateExit(profile, sibling)) < limit;
                });
                if (selected is null)
                    return new IntakeRow(options, null, options.Length == 0 ? "No compatible route" : "Wait for a free starting IP");
                siblings.Add(routes.First(route => route.Id == selected.Id));
                slots--;
                return new IntakeRow(options, selected.Id, "");
            }).ToArray();
        }
    }

    public object QueuePreparedDownloads(DownloadDraft[] drafts, string?[] selection, DownloadBatchOptions? options = null,
        bool confirmedServiceRoutesOnly = false) =>
        QueuePreparedDownloads(drafts, selection, options, confirmedServiceRoutesOnly, null);

    public object QueuePreparedDownloads(DownloadDraft[] drafts, string?[] selection, DownloadBatchOptions? options,
        bool confirmedServiceRoutesOnly, bool[]? adaptiveRoutes)
    {
        var result = PlanOrQueueDownloads(drafts, selection, options, confirmedServiceRoutesOnly, adaptiveRoutes, preview: false);
        return new { added = result.Added, duplicates = result.Duplicates, items = result.Receipts };
    }

    public DownloadQueuePreview PreviewPreparedQueue(DownloadDraft[] drafts, string?[] selection, DownloadBatchOptions? options = null,
        bool confirmedServiceRoutesOnly = false, bool[]? adaptiveRoutes = null) =>
        PlanOrQueueDownloads(drafts, selection, options, confirmedServiceRoutesOnly, adaptiveRoutes, preview: true).Preview;

    public object CommitReviewedQueue(DownloadDraft[] drafts, string?[] selection, DownloadBatchOptions? options,
        bool confirmedServiceRoutesOnly, bool[]? adaptiveRoutes, string expectedRevision)
    {
        lock (gate)
        {
            var review = PreviewPreparedQueue(drafts, selection, options, confirmedServiceRoutesOnly, adaptiveRoutes);
            if (!string.Equals(review.Revision, expectedRevision, StringComparison.OrdinalIgnoreCase))
                throw new DownloadQueueRevisionException(review.Revision);
            return QueuePreparedDownloads(drafts, selection, options, confirmedServiceRoutesOnly, adaptiveRoutes);
        }
    }

    private sealed record PlannedDownloadQueue(string[] Added, int Duplicates, DownloadQueueItemReceipt[] Receipts,
        DownloadQueuePreview Preview, DownloadQueueBatchReceipt? Batch = null);
    private sealed record QueueBatchIdentity(string Id, string RequestHash, string? ApprovedRevision);

    private PlannedDownloadQueue PlanOrQueueDownloads(DownloadDraft[] drafts, string?[] selection, DownloadBatchOptions? options,
        bool confirmedServiceRoutesOnly, bool[]? adaptiveRoutes, bool preview, QueueBatchIdentity? operation = null)
    {
        if (drafts.Length != selection.Length || drafts.Length == 0) throw new FormatException(I18n.Diagnostic("The selection is incomplete.", "4631d53520b0"));
        if (adaptiveRoutes is not null && adaptiveRoutes.Length != drafts.Length) throw new FormatException(I18n.Diagnostic("The route options are incomplete.", "cf595acc3de2"));
        options ??= new();
        _ = ValidateBatchOptions(options);
        lock (gate)
        {
            bool needsRoutes = selection.Any(route => route is not null) ||
                drafts.Any(draft => draft.Kind == "http" && !IsOverlayHost(draft.Job.Host));
            var routes = needsRoutes ? IntakeRoutes(drafts.Select(draft => draft.Job).ToArray()) : [];
            var common = needsRoutes ? CommonIntakeAccount(drafts, routes) : null;
            var jobsByKey = new Dictionary<string, (string TaskId, int? Input)>(StringComparer.Ordinal);
            foreach (var existing in state.Jobs) jobsByKey.TryAdd(JobInputKey(existing), (existing.Id, null));
            List<DownloadItem> prepared = [];
            int duplicates = 0;
            var receipts = new DownloadQueueItemReceipt[drafts.Length];
            var assessments = new DownloadQueuePreviewItem[drafts.Length];
            List<(string CaptureId, string TaskId)> duplicateCaptures = [];
            for (var index = 0; index < drafts.Length; index++)
            {
                var draft = drafts[index];
                int input = index + 1;
                try
                {
                    if (!state.YouTube.Enabled && draft.Kind == "youtube")
                        throw new DownloadQueueSelectionException(input, "service-disabled", I18n.Diagnostic("The YouTube download is disabled under Settings → Plugins.", "d8d4828feb14"));
                    if (draft.LinkReview is { } review)
                    {
                        if (review.RouteId != "local" && review.RouteId != selection[index])
                            throw new LinkInspectionRouteChangedException();
                        RequireFreshLinkInspection(review, DateTimeOffset.UtcNow);
                        RequireLinkPreviewRoute(review.RouteId!, review.RouteRevision!);
                    }
                    if (draft.IndexerNzbApproval is { } indexer && draft.Job.NzbMetadata is { } acquisition)
                    {
                        RequireIndexerNzbFresh(indexer.ExpiresAt);
                        RequireIndexerNzbAcquisition(indexer.Provider, acquisition.RouteId, indexer.RouteRevision);
                    }
                    if (draft.BrowserOrigin?.CaptureId is { } captureId && FindBrowserCapture(captureId)?.Receipt.Status != "route-selection")
                        throw new BrowserCaptureClosedException(captureId);
                    var key = draft.Key;
                    if (jobsByKey.TryGetValue(key, out var existing))
                    {
                        if(draft.Job.PublicMovie && existing.Input==null)
                        {
                            var previous=state.Jobs.First(job=>job.Id==existing.TaskId);
                            if(!previous.PublicMovie || previous.MediaRouteCountry!=draft.Job.MediaRouteCountry ||
                                previous.RequiredRoute!=selection[index])
                                throw new DownloadQueueRouteException(input,"existing-route",
                                    "This media address is already part of a job with another connection.");
                        }
                        duplicates++;
                        receipts[index] = new(input, existing.TaskId, "already-queued") { DuplicateOfInput = existing.Input };
                        assessments[index] = new(input, "already-queued", draft.Kind,
                            ExistingTaskId: existing.Input is null ? existing.TaskId : null, DuplicateOfInput: existing.Input);
                        if (draft.BrowserOrigin?.CaptureId is { } duplicate) duplicateCaptures.Add((duplicate, existing.TaskId));
                        continue;
                    }
                    if (MatchingDownloadLinkFilter(state.DownloadLinkFilters, draft.Job.Host, draft.Link,
                        draft.PreviewFacts?.Name ?? draft.FileName) is { Allow: false })
                        throw new DownloadQueueSelectionException(input, "link-filter", I18n.Diagnostic("A link filter excludes this job.", "1d2822feb0be"));
                    var match = ResolvePackageRule(draft, options, selection[index]);
                    if (draft.Job.Builtin != null) match = match with { Options = match.Options with { StartPaused = true } };
                    var job = ApplyBatchOptions(draft, match, index + 1);
                    var selected = selection[index] is { } route
                        ? IntakeOptions(job, routes, common).FirstOrDefault(option => option.Id == route) : null;
                    if (selection[index] is not null && selected is null)
                        throw new DownloadQueueRouteException(input, "route-incompatible", I18n.Diagnostic("The selected connection is no longer permitted.", "6b310c82452f"));
                    if (confirmedServiceRoutesOnly && (job.Kind is "torrent" or "usenet") &&
                        selected is not { Offline: false, Capability.Confirmed: true })
                        throw new DownloadQueueRouteException(input, "route-unconfirmed", I18n.Diagnostic("This torrent or NZB order lacks a currently confirmed route.", "48fe97996892"));
                    if (job.Kind == "dash" && job.DashExpectedRevision is null && selected is not null &&
                        draft.PreviewFacts is { DashRevision: { } mediaRevision } facts && facts.RouteId == selected.Id)
                        job.DashExpectedRevision = mediaRevision;
                    if (job.Kind == "hls" && job.HlsExpectedRevision is null && selected is not null &&
                        draft.PreviewFacts is { HlsRevision: { } playlistRevision } hls && hls.RouteId == selected.Id)
                        job.HlsExpectedRevision = playlistRevision;
                    ApplyIntakeSelection(job, selected, routes);
                    if (draft.LinkReview is { RouteId: { } inspectedRoute, RouteRevision: { } inspectedRevision } linkReview)
                        job = job with { LinkIntake = new(inspectedRoute,
                            inspectedRoute == "local" ? "Local service (loopback)" : state.Profiles.Find(profile => profile.Id == inspectedRoute)?.Name ?? inspectedRoute,
                            inspectedRevision, DateTimeOffset.UtcNow, linkReview.FromProtectedReference)
                            { InspectionId = linkReview.InspectionId, EvidenceExpiresAt = linkReview.ExpiresAt } };
                    if (draft.LinkReview is null && adaptiveRoutes?[index] == true && selected?.Id != DirectRoute && job.AppliedHosterRule is null && AdaptiveGuest(job))
                    {
                        job.AdaptiveRouting = true;
                        job.AdaptiveInitialRoute = selected?.Id;
                        job.RequiredRoute = null;
                    }
                    if (selected?.Account is not null) job = job with { CheckedPremiumRequired = true };
                    if (selected is not null && draft.Prepared is { } link && link.Route == selected.Id &&
                        link.At >= DateTimeOffset.UtcNow.AddMinutes(-10) && ReferenceEquals(FindAccount(job.AccountName), link.Account))
                    {
                        job.ResolvedAccountLink = link.Target.AbsoluteUri;
                        job.ResolvedAccountAt = link.At;
                    }
                    RecordDecision(job, match.Options.StartPaused ? "paused" : selected is null ? "batch-wait" : "batch-assigned",
                        match.Options.StartPaused ? "The leftist has taken over the order paused." :
                        selected is null ? "Automatic allocation of a compatible protected route." : "Route confirmed in import.", selected?.Id);
                    prepared.Add(job);
                    receipts[index] = new(input, job.Id, "queued", selected?.Id);
                    assessments[index] = new(input, "ready", job.Kind, selected?.Id)
                    {
                        Package = job.Package, Category = job.ContentCategory, CategoryBasis = DescribeCategoryBasis(job, TaskCategory(job)),
                        OutputFolder = job.OutputFolder ?? state.Settings.Folder,
                        StartPaused = match.Options.StartPaused, MatchedPackageRules = job.MatchedPackageRules,
                        ArchivePolicy = ArchivePolicyFor(job, state),
                        UsenetPar2Repair = job.Kind == "usenet" ? job.UsenetPar2Repair ?? state.Settings.UsenetPar2Repair : null
                    };
                    jobsByKey.Add(key, (job.Id, input));
                }
                catch (Exception error) when (preview && error is FormatException or IOException or ArgumentException or NotSupportedException)
                {
                    var (code, detail) = QueuePreviewError(error);
                    assessments[index] = new(input, "blocked", draft.Kind, selection[index], Code: code, Detail: detail);
                }
            }
            if (preview)
            {
                var report = new DownloadQueuePreview(assessments);
                if (report.CanCommit) report = report with { Revision = DownloadQueueRevision(drafts, prepared, routes, assessments) };
                return new([], duplicates, [], report);
            }
            var browserUpdates = prepared.Select(job => CloseBrowserCapture(job.BrowserOrigin?.CaptureId, "queued", job.Id))
                .Concat(duplicateCaptures.Select(duplicate => CloseBrowserCapture(duplicate.CaptureId, "already-queued", duplicate.TaskId))).OfType<BrowserCaptureBookmark>()
                .DistinctBy(item => item.Receipt.CaptureId).ToArray();
            var added = prepared.Select(job => job.Id).ToArray();
            var committedBatch = operation is null ? null : new DownloadQueueBatchReceipt(operation.Id, DateTimeOffset.UtcNow, added, duplicates, receipts)
            { ApprovedRevision = operation.ApprovedRevision };
            var bookmark = operation is not null && committedBatch is not null ? new DownloadQueueBatchBookmark(operation.RequestHash, committedBatch) : null;
            SaveTorrentAwareIntake(prepared, drafts.Select(draft => draft.Job), browserUpdates, bookmark);
            return new(added, duplicates, receipts, new(assessments), committedBatch);
        }
    }

    private string DownloadQueueRevision(DownloadDraft[] drafts, List<DownloadItem> prepared, Profile[] routes,
        DownloadQueuePreviewItem[] assessments)
    {
        var descriptor = new
        {
            inputs = drafts.Select(draft => new
            {
                draft.Key, draft.Link, draft.Kind, draft.ExpectedChecksum, draft.Category, draft.Tags, draft.TorrentSelection,
                ReviewRoute = draft.LinkReview?.RouteRevision, Inspection = draft.LinkReview?.InspectionId,
                IndexerRoute = draft.IndexerNzbApproval?.RouteRevision, NzbDigest = draft.NzbManifest?.ContentSha256,
                draft.Job.AresAllowDiscovery
            }).ToArray(),
            assessments,
            plan = prepared.Select(job => new
            {
                job.Package, job.OutputFolder, job.OutputNamePattern, job.Comment, job.Priority, job.Status, job.ContentCategory, job.ContentCategoryBasis,
                job.ContentTags, job.AutoExtractZip, job.AutoExtractAdditionalFormats, job.AutoExtractSplitZip, job.ArchiveFolder,
                job.UsenetPar2Repair, job.HlsMaximumHeight, job.DownloadLimitKiB, job.HttpConnections, job.NotBefore, job.DestinationPolicy,
                job.RequiredRoute, job.AccountName, job.AdaptiveRouting, job.AdaptiveInitialRoute, job.ResolvedAccountLink,
                job.HlsAudioLanguage, job.HlsAudioName,job.HlsSubtitleLanguage,job.HlsSubtitleName, job.HlsExpectedRevision, job.DashOutput, job.DashLanguage,
                job.DashPeriod, job.DashAllPeriods,job.DashAudioSelection,
                transport = QueueRouteRevisionBasis(routes.FirstOrDefault(profile => profile.Id == (job.RequiredRoute ?? job.AdaptiveInitialRoute)))
            }).ToArray()
        };
        return Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(descriptor, Storage.Json)));
    }

    private object? QueueRouteRevisionBasis(Profile? profile, string? transportKey = null)
    {
        if (profile is null) return null;
        string key = transportKey ?? TransportKey(profile, CoreFor(profile));
        var stages = CaptureDownloadPath(profile, key);
        var supporting = stages.Where(hop => hop.ProfileId is { } id && id != profile.Id)
            .Select(hop => state.Profiles.Find(item => item.Id == hop.ProfileId))
            .OfType<Profile>().DistinctBy(item => item.Id, StringComparer.Ordinal)
            .Select(item => new { item.Id, item.Type, item.Data, item.LocalProxyPassword, item.JuicityUnderlayOverride }).ToArray();
        return new { key, profile.Type, profile.Data, stages, supporting };
    }

    internal static async Task<object> QueueSavedDownloadLinks(DownloadQueueLinksInput request, bool preview, CancellationToken token)
    {
        await using var engine = new Engine(Storage.Read());
        return await engine.QueueDownloadLinks(request, preview, token);
    }

    public DownloadQueueBatchReceipt QueueBatchReceipt(string id)
    {
        lock (gate) return ReadQueueBatchReceipt(state, id);
    }

    internal static DownloadQueueBatchReceipt SavedQueueBatchReceipt(string id) => ReadQueueBatchReceipt(Storage.Read(), id);

    private static DownloadQueueBatchReceipt ReadQueueBatchReceipt(State state, string id)
    {
        var key = QueueOperationId(id);
        return state.QueueBatchLedger?.LastOrDefault(entry => entry.Receipt.OperationId == key)?.Receipt is { } receipt ? CopyQueueBatch(receipt) :
            throw new FileNotFoundException(I18n.Diagnostic("The stacking document is not stored.", "30cedad5cd17"));
    }

    private static string QueueOperationId(string id) => Guid.TryParseExact(id, "N", out var key) ? key.ToString("N") :
        throw new FormatException(I18n.Diagnostic("Provide a 32-digit stack identifier.", "616d38adb6bd"));

    private static DownloadQueueBatchReceipt CopyQueueBatch(DownloadQueueBatchReceipt receipt) =>
        receipt with { Added = [.. receipt.Added], Items = [.. receipt.Items] };

    public async Task<object> QueueDownloadLinks(DownloadQueueLinksInput request, bool preview, CancellationToken token)
    {
        if (request.Urls is not { Length: > 0 and <= 500 } urls)
            throw new FormatException(I18n.Diagnostic("Give 1 to 500 addresses.", "52818759678b"));
        if (request.ExpectedRevision is { } revision && (revision.Length != 64 || !revision.All(Uri.IsHexDigit)))
            throw new FormatException(I18n.Diagnostic("Specify the SHA-256 version from the stack preview.", "6c0229b3472e"));
        if (request.Route == DirectRoute)
            throw new FormatException(I18n.Diagnostic("Choose a protected route or leave the assignment MultiTunnelDL.", "6dfe38b75540"));

        QueueBatchIdentity? operation = null;
        if (request.OperationId is { } operationId)
        {
            string key = QueueOperationId(operationId);
            if (!preview)
            {
                var canonical = request with { Urls = urls.Select(url => url?.Trim() ?? "").ToArray(), OperationId = null, ExpectedRevision = null };
                string requestHash = Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(canonical, Storage.Json)));
                operation = new(key, requestHash, request.ExpectedRevision);
                lock (gate)
                    if (ReplayQueueBatch(operation) is { } replay) return replay;
            }
        }

        var drafts = new List<DownloadDraft>(urls.Length);
        var positions = new List<int>(urls.Length);
        var assessed = new DownloadQueuePreviewItem[urls.Length];
        for (int index = 0; index < urls.Length; index++)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                if (string.IsNullOrWhiteSpace(urls[index])) throw new FormatException(I18n.Diagnostic("The address is missing.", "51b3db1c7378"));
                var draft = await PrepareDownload(new(urls[index].Trim()), token);
                if (request.Category is not null || request.Tags is not null)
                    draft.SetClassification(request.Category, request.Tags);
                drafts.Add(draft);
                positions.Add(index);
            }
            catch (Exception error) when (error is FormatException or ArgumentException or NotSupportedException)
            {
                var (code, detail) = QueuePreviewError(error);
                if (!preview) throw new DownloadQueueSelectionException(index + 1, code, detail);
                assessed[index] = new(index + 1, "blocked", Code: code, Detail: detail);
            }
        }
        var batch = new DownloadBatchOptions(Package: request.Package, NamePattern: request.NamePattern, Priority: request.Priority,
            StartPaused: true, DownloadLimitKiB: request.DownloadLimitKiB, NotBefore: request.NotBefore);
        _ = ValidateBatchOptions(batch);
        if (drafts.Count == 0) return new DownloadQueuePreview(assessed);

        lock (gate)
        {
            token.ThrowIfCancellationRequested();
            if (operation is not null && ReplayQueueBatch(operation) is { } replay) return replay;
            var distinct = drafts.DistinctBy(draft => draft.Key, StringComparer.Ordinal).ToArray();
            var routes = PlanDownloads(distinct);
            var suggested = distinct.Select((draft, index) => (draft.Key, routes[index].SuggestedRoute))
                .ToDictionary(item => item.Key, item => item.SuggestedRoute, StringComparer.Ordinal);
            var selection = drafts.Select(draft => request.Route ?? suggested[draft.Key]).ToArray();
            if (selection.Contains(DirectRoute))
                throw new FormatException(I18n.Diagnostic("Choose a protected route or leave the assignment MultiTunnelDL.", "6dfe38b75540"));
            if (!preview)
            {
                if (request.ExpectedRevision is { } expected)
                {
                    var checkedQueue = PreviewPreparedQueue(drafts.ToArray(), selection, batch);
                    if (!string.Equals(checkedQueue.Revision, expected, StringComparison.OrdinalIgnoreCase))
                        throw new DownloadQueueRevisionException(checkedQueue.Revision);
                }
                if (operation is null) return QueuePreparedDownloads(drafts.ToArray(), selection, batch);
                var committed = PlanOrQueueDownloads(drafts.ToArray(), selection, batch, false, null, preview: false, operation);
                return CopyQueueBatch(committed.Batch!);
            }

            var current = PreviewPreparedQueue(drafts.ToArray(), selection, batch);
            foreach (var item in current.Items)
            {
                int original = positions[item.Input - 1];
                assessed[original] = item with
                {
                    Input = original + 1,
                    DuplicateOfInput = item.DuplicateOfInput is int duplicate ? positions[duplicate - 1] + 1 : null
                };
            }
            return new DownloadQueuePreview(assessed) { Revision = positions.Count == urls.Length ? current.Revision : null };
        }
    }

    private DownloadQueueBatchReceipt? ReplayQueueBatch(QueueBatchIdentity identity)
    {
        var saved = state.QueueBatchLedger?.LastOrDefault(item => item.Receipt.OperationId == identity.Id);
        if (saved is null) return null;
        if (saved.RequestHash != identity.RequestHash) throw new DownloadQueueOperationConflictException(identity.Id);
        return CopyQueueBatch(saved.Receipt) with { Replayed = true };
    }

    private static (string Code, string Detail) QueuePreviewError(Exception error) => error switch
    {
        IDownloadQueueSelectionProblem selection => (selection.Code, selection.Detail),
        BrowserCaptureClosedException => ("browser-capture-closed", error.Message),
        LinkInspectionRouteChangedException => ("link-route-changed", error.Message),
        LinkInspectionReferenceExpiredException => ("link-reference-expired", error.Message),
        IndexerNzbReviewException nzbReview => (nzbReview.Code, nzbReview.Message),
        FormatException or ArgumentException => ("invalid-input", "This input is invalid for the queue."),
        _ => ("unavailable", "The selection or destination is currently not available.")
    };

    private DownloadItem ApplyBatchOptions(DownloadDraft draft, PackageRuleMatch match, int packageIndex,
        bool captureArchiveDefault = true)
    {
        var batch = match.Options;
        return draft.Job with
        {
            Package = batch.Package,
            MatchedPackageRules = match.MatchedRules.Length == 0 ? null : [.. match.MatchedRules],
            OutputFolder = draft.Job.Plugin?.ApprovedFolder is { } relative
                ? LocalShareFiles.ValidateLocalOutputDirectory(Path.Combine(batch.Folder ?? state.Settings.Folder, relative))
                : batch.Folder,
            OutputNamePattern = batch.NamePattern,
            ContentCategory = draft.Job.ContentCategory ?? (draft.Category == ContentCategories.Unknown ? null : draft.Category),
            ContentCategoryBasis = draft.Job.ContentCategoryBasis ?? (draft.Job.ContentCategory is null &&
                draft.Category != ContentCategories.Unknown ? "file-name" : null),
            ContentTags = draft.Job.ContentTags?.ToArray(),
            SearchDetails = draft.Job.SearchDetails?.Copy(),
            PackageIndex = packageIndex, Priority = batch.Priority, Comment = batch.Comment,
            TorrentSelection = draft.TorrentSelection,
            JobArchivePasswords = draft.ImportedArchivePasswords.Length == 0 ? null : [.. draft.ImportedArchivePasswords],
            AutoExtractZip = batch.AutoExtractZip ?? (captureArchiveDefault ? state.AutoExtractZip : null),
            AutoExtractAdditionalFormats = batch.AutoExtractAdditionalFormats,
            AutoExtractSplitZip = batch.AutoExtractSplitZip, ArchiveFolder = batch.ArchiveFolder,
            UsenetPar2Repair = draft.Kind == "usenet" ? batch.UsenetPar2Repair : null,
            HlsMaximumHeight = batch.HlsMaximumHeight,
            DownloadLimitKiB = batch.DownloadLimitKiB ?? 0,
            HttpConnections = draft.Kind == "http" ? batch.HttpConnections : null,
            DestinationPolicy = batch.DestinationPolicy,
            NotBefore = batch.NotBefore,
            Status = batch.StartPaused ? "Paused" : "Waiting"
        };
    }

    private void SaveTorrentAwareIntake(IReadOnlyCollection<DownloadItem> added, IEnumerable<DownloadItem> metadata,
        BrowserCaptureBookmark[]? browserUpdates = null, DownloadQueueBatchBookmark? batch = null)
    {
        var previousEvents = state.TaskEvents.ToArray();
        var previousTrackers = state.TorrentTrackerLibrary;
        var previousCaptureLedger = state.BrowserCaptureLedger;
        var previousBatchLedger = state.QueueBatchLedger;
        long previousSequence = state.TaskEventSequence;
        try
        {
            LearnQueuedTorrentTrackers(metadata);
            state.Jobs.AddRange(added);
            foreach (var job in added) TaskEvent(job, "created");
            if (browserUpdates is { Length: > 0 }) state.BrowserCaptureLedger = MergeBrowserCaptures(browserUpdates);
            if (batch is not null) state.QueueBatchLedger = [.. (previousBatchLedger ?? []).TakeLast(31), batch];
            if (batch is not null || added.Count > 0 || !ReferenceEquals(previousTrackers, state.TorrentTrackerLibrary) ||
                !ReferenceEquals(previousCaptureLedger, state.BrowserCaptureLedger)) Storage.Save(state);
            if (browserUpdates is not null)
                foreach (var item in browserUpdates) browserCaptures.Remove(item.Receipt.CaptureId);
        }
        catch
        {
            foreach (var job in added) state.Jobs.Remove(job);
            state.TaskEvents = [.. previousEvents];
            state.TaskEventSequence = previousSequence;
            state.TorrentTrackerLibrary = previousTrackers;
            state.BrowserCaptureLedger = previousCaptureLedger;
            state.QueueBatchLedger = previousBatchLedger;
            torrentPolicyCache = null;
            throw;
        }
    }

    private void ApplyIntakeSelection(DownloadItem job, IntakeRoute? selected, Profile[] routes)
    {
        if(job.PublicMovie)
        {
            ApplyAccountChoice(job,new(null,[],"manual-route"));
            job.RequiredRoute=selected?.Id;
            return;
        }
        var account = FindAccount(selected?.Account);
        if (account is not null)
        {
            var accountRoutes = selected!.Id == DirectRoute ? state.Profiles.ToArray() : [routes.First(route => route.Id == selected.Id)];
            ApplyAccountChoice(job, IntakeAccount(job, accountRoutes, account.Name));
        }
        else
        {
            var guest = job.Kind == "http" && !IsOverlayHost(job.Host) ? IntakeAccount(job, routes) : null;
            ApplyAccountChoice(job, new(null, guest?.Avoid ?? [], "manual-route", guest?.Rule));
        }
        job.RequiredRoute = selected?.Id;
    }

    private static string JobInputKey(DownloadItem job)
    {
        if(job.Recording is { } rec)return rec.Identity;
        if (job.Plugin?.SelectionKey is { } plugin) return "extension:" + plugin;
        if (job.Kind == "dash") return Dash.Key(job.Url, job.DashOutput, job.DashLanguage, job.DashPeriod, job.DashAllPeriods,job.DashAudioSelection);
        if (job.Kind == "hls") return Hls.Key(job.Url, job.HlsAudioLanguage, job.HlsAudioName,job.HlsSubtitleLanguage,job.HlsSubtitleName);
        if (job.Kind == I2pTorrentKind && job.Url.StartsWith("magnet:", StringComparison.OrdinalIgnoreCase))
            return "magnet-i2p:" + Torrent.I2pMagnetId(job.Url);
        if ((job.TorrentData ?? job.NzbData) is string data)
            return (job.TorrentData is null ? ".nzb" : job.Kind == I2pTorrentKind ? ".torrent-i2p" : ".torrent") +
                Convert.ToHexString(SHA256.HashData(Convert.FromBase64String(data))).ToLowerInvariant() + (job.TorrentPreferV2 ? ":v2" : "");
        if (job.Kind == "ed2k") return Ed2kTransfer.Key(Ed2kFile.Parse(job.Url));
        if (job.Kind == "gnutella") return Gnutella.Parse(job.Url).Key;
        if (job.Kind == "ares") return AresKey(AresDownload.Describe(job.Url));
        if (job.Kind == "fasttrack") return FastTrackSource.Parse(job.Url).Key;
        return job.Url.StartsWith("magnet:", StringComparison.OrdinalIgnoreCase) ? "magnet:" + Torrent.MagnetId(job.Url) : job.Url;
    }

    private static bool SeparateExitNeeded(DownloadItem job) =>
        job.Kind is "http" or "hls" or "dash" or "ftp" && !IsOverlayHost(job.Host);

    private static bool SeparateExit(Profile first, Profile second) =>
        first.Id != second.Id && NormalizeUsageExit(RecentExit(first)) is string left &&
        NormalizeUsageExit(RecentExit(second)) is string right && left != right;

    private bool HasDistinctFreeExit(string host, Profile profile)
    {
        var exit = UsageExit(profile);
        return running.Values.Where(transfer => UsageHost(transfer.Host) == UsageHost(host))
            .All(transfer => profile.Id != transfer.ProfileId && exit is not null &&
                transfer.ExitAddress is not null && exit != transfer.ExitAddress);
    }

    private IEnumerable<Profile?> BatchOrder(DownloadItem job, Profile?[] profiles)
    {
        var favorites = job.Kind switch
        {
            "torrent" => state.Settings.TorrentFavorites,
            "usenet" or "nzb" => state.Settings.NzbFavorites,
            _ => state.Settings.FileSharingFavorites
        };
        if (job.Kind is "torrent" or "usenet" or "nzb")
            return profiles.OfType<Profile>().OrderByDescending(profile => UsesLauncherForNews(job, profile))
                .ThenByDescending(profile => favorites.Contains(profile.Id))
                .ThenByDescending(profile => profile.MeasuredDownload ?? profile.BytesPerSecond ?? 0)
                .ThenBy(profile => profile.Latency ?? int.MaxValue);
        var ordered = OrderForDestination(profiles, job.Host).OrderByDescending(profile => profile is not null && favorites.Contains(profile.Id));
        return SeparateExitNeeded(job) ? PreferLessUsed(profiles, ordered, UsageHostFor(job)) : ordered;
    }

    private AccountChoice IntakeAccount(DownloadItem job, Profile?[] routes, string? preferred = null) =>
        EvaluateAccount(job.Host, job.Url.StartsWith("https:", StringComparison.OrdinalIgnoreCase),
            routes, reserve: false, verifiedPremiumOnly: true, preferredAccount: preferred);

    private Account? CommonIntakeAccount(DownloadDraft[] drafts, Profile[] routes)
    {
        var jobs = drafts.Select(draft => draft.Job).Where(job => job.Kind == "http" && !job.PublicMovie && !IsOnion(job.Host)).ToArray();
        if (jobs.Select(job => job.Host).Distinct(StringComparer.OrdinalIgnoreCase).Take(2).Count() < 2) return null;
        return state.Accounts.FirstOrDefault(account => AccountProviders.Category(account.Provider) == "Multihoster" &&
            VerifiedAccount(account) && CurrentPlan(account) == "premium" &&
            jobs.All(job => IntakeAccount(job, routes, account.Name).Account is not null));
    }

    private IntakeRoute[] IntakeOptions(DownloadItem job, Profile[] routes, Account? common)
    {
        var probe = job with { RequiredRoute = null, TriedRoutes = [], AvoidRoutes = [] };
        var rule = job.Kind == "http" && !IsOverlayHost(job.Host) ? HosterRuleFor(job.Host) : null;
        var isAccountLink = job.Kind == "http" && job.Builtin is null && !job.PublicMovie && !IsOverlayHost(job.Host);
        var guest = isAccountLink ? IntakeAccount(job, []) : null;
        var choices = BatchOrder(probe, routes).OfType<Profile>().Where(route => Suitable(
            route.Id == NativeWindowsRoute ? probe with { RequiredRoute = NativeWindowsRoute } : probe, route)).Select(route =>
        {
            var account = isAccountLink ? IntakeAccount(job, [route], common?.Name).Account ??
                IntakeAccount(job, [route]).Account : null;
            if (account is null && (rule?.AllowGuest == false || guest?.Avoid.Contains(route.Id) == true ||
                guest?.GuestRoute is string only && route.Id != only)) return null;
            return DescribeRoute(route, account, UsageHostFor(job)) with { Capability = DownloadServiceStatus(job, route) };
        }).OfType<IntakeRoute>().OrderByDescending(route => common is not null && route.Account == common.Name)
            .ThenByDescending(route => route.Capability?.Confirmed == true).ToList();
        var direct = DirectIntakeAccount(job);
        if (MayUseDirect(job, direct))
        {
            var usage = DescribeUsage(UsageProfile(DirectRoute), UsageExit(null), UsageHostFor(job));
            choices.Add(new(DirectRoute, DirectName,
                usage.Exit, direct?.Name, InUse: usage.Active > 0, Usage: usage, AccountProvider: direct?.Provider,
                Capability: DownloadServiceStatus(job, null)));
        }
        return choices.ToArray();
    }

    private Profile[] IntakeRoutes(DownloadItem[] jobs)
    {
        var routes = DownloadCandidates(includeI2p: jobs.Any(job => IsI2p(job.Host)),
            includeNewsLauncher: jobs.Any(job => job.Kind == "usenet"));
        if (jobs.Any(job => job.Kind == "ed2k")) routes = routes.Append(Ed2kVpnCandidate());
        if (jobs.Any(job => job.Kind == "gnutella")) routes = routes.Append(GnutellaVpnCandidate());
        if (jobs.Any(job => job.Kind == "ares")) routes = routes.Append(AresVpnCandidate());
        if (jobs.Any(job => job.Kind == "fasttrack")) routes = routes.Append(FastTrackVpnCandidate());
        return routes.OfType<Profile>().DistinctBy(profile => profile.Id).ToArray();
    }

    public async Task<IntakeCheck> CheckIntakeRoute(DownloadDraft draft, string routeId, CancellationToken token)
    {
        Profile? route;
        Lease lease;
        string key;
        string ping;
        string? windowsAdapter;
        NewsServer? news;
        Account? account;
        var job = draft.Job;
        lock (gate)
        {
            var available = IntakeRoutes([job]);
            var option = IntakeOptions(job, available, null).FirstOrDefault(item => item.Id == routeId)
                ?? throw new IOException(I18n.Diagnostic("The route is no longer available for this order.", "02d901d4b230"));
            route = option.Id == DirectRoute ? null : available.First(profile => profile.Id == routeId);
            account = FindAccount(option.Account);
            ping = state.Settings.ProbeUrl;
            news = state.NewsServer;
            var core = CoreFor(route);
            key = TransportKey(route, core);
            lease = Borrow(key, route, core);
            windowsAdapter = route is null ? WindowsDownloadAdapter() : null;
        }
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token, lifetime.Token);
            timeout.CancelAfter(TimeSpan.FromSeconds(12));
            var clock = Stopwatch.StartNew();
            var transport = await lease.Transport.WaitAsync(timeout.Token);
            if (route?.Id is I2pRoute or I2pTorrentRoute)
                return new(null, null, null, await CheckJob(transport, job, news, null, timeout.Token));
            var latency = Observe<double?>(async ct =>
            {
                using var request = new HttpRequestMessage(HttpMethod.Head, WebUrl(ping));
                request.Options.Set(Transport.NoRedirect, true);
                using var reply = await transport.Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
                return clock.Elapsed.TotalMilliseconds;
            }, null);
            var speed = Observe<double?>(ct => Measure(transport, ct), null);
            var exit = route?.Type == "tor" ? Task.FromResult<string?>(null) : Observe(ct => ReadIntakeExit(transport, ct), null);
            var service = Observe(ct => CheckJob(transport, job, news, account, ct), "Service verification not confirmed · time limit or connection error.");
            await Task.WhenAll(latency, speed, exit, service);
            token.ThrowIfCancellationRequested();
            lock (gate)
            {
                if (route is not null)
                {
                    if (latency.Result is double ms) route.Latency = (int)ms;
                    if (speed.Result is double rate) route.MeasuredDownload = rate;
                    if (exit.Result is string address) { route.ExitAddress = address; route.ExitCheckedAt = DateTimeOffset.UtcNow; }
                    Storage.Save(state);
                }
                if (windowsAdapter is not null && windowsAdapter == WindowsDownloadAdapter() &&
                    NormalizeUsageExit(exit.Result) is string windowsAddress)
                    measuredWindowsExit = (windowsAdapter, windowsAddress, DateTimeOffset.UtcNow);
            }
            return new(latency.Result, speed.Result, exit.Result, service.Result);

            async Task<T> Observe<T>(Func<CancellationToken, Task<T>> check, T unavailable)
            {
                try { return await check(timeout.Token); }
                catch (Exception error) when (error is IOException or HttpRequestException or SocketException or
                    FormatException or OperationCanceledException or System.Security.Authentication.AuthenticationException)
                { return unavailable; }
            }
        }
        finally { Return(key, lease); }
    }

    public async Task CheckIntakeExit(string id, CancellationToken token)
    {
        Profile route;
        Lease lease;
        string key;
        lock (gate)
        {
            var available = DownloadCandidates().FirstOrDefault(profile => profile?.Id == id && profile.Type != "tor");
            if (available is null) return;
            route = available;
            var core = CoreFor(route);
            key = TransportKey(route, core);
            lease = Borrow(key, route, core);
        }
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token, token);
            timeout.CancelAfter(TimeSpan.FromSeconds(route.Type == Transport.ChainProfileType ? 80 : route.Type == "upstream/psiphon" ? 32 : 8));
            var transport = await lease.Transport.WaitAsync(timeout.Token);
            if (await ReadIntakeExit(transport, timeout.Token) is not string exit) return;
            lock (gate)
            {
                route.ExitAddress = exit;
                route.ExitCheckedAt = DateTimeOffset.UtcNow;
                Storage.Save(state);
            }
        }
        catch (Exception error) when (!token.IsCancellationRequested &&
            error is IOException or SocketException or HttpRequestException or OperationCanceledException) { }
        finally { Return(key, lease); }
    }

    private static async Task<string?> ReadIntakeExit(Transport transport, CancellationToken token)
    {
        using var reply = await transport.Client.GetAsync(IpFour, HttpCompletionOption.ResponseHeadersRead, token);
        reply.EnsureSuccessStatusCode();
        await using var body = await reply.Content.ReadAsStreamAsync(token);
        return IPAddress.TryParse(System.Text.Encoding.ASCII.GetString(await Torrent.ReadBounded(body, 128, token)).Trim(),
            out var ip) ? (ip.IsIPv4MappedToIPv6 ? ip.MapToIPv4() : ip).ToString() : null;
    }

    private static async Task<double?> Measure(Transport transport, CancellationToken token) =>
        await SpeedRequest(transport.Client, false, 256 * 1024, token);

    private async Task<string> CheckJob(Transport transport, DownloadItem job, NewsServer? news, Account? account, CancellationToken token)
    {
        if (job.Kind == "youtube")
            return "The video file is only determined via this route at the start.";
        if (job.Kind == "ed2k")
            return "The eD2k sources are contacted via this route at the start.";
        if (job.Kind == "gnutella")
            return Gnutella.Parse(job.Url).PushId is null
                ? "The Gnutella-Peer will be contacted at the start via this route."
                : "The Gnutella Push job checks the return channel at start and waits for the matching GIV.";
        if (job.Kind == "ares")
            return "Ares file sources are contacted via the protected route at launch.";
        if (job.Kind == "fasttrack")
            return "FastTrack file sources are contacted via the protected route at launch.";
        if (job.Kind == I2pTorrentKind)
            return job.TorrentData is null
                ? "Metadata is retrieved and checked via SAM when I2P peers are launched."
                : "I2P trackers and I2P peers run on SAM.";
        if (job.Kind == "torrent")
        {
            if (job.TorrentData is null && !job.Url.StartsWith("magnet:", StringComparison.OrdinalIgnoreCase))
                return "Torrent source · " + await CheckLinkHeaders(transport, job.Url, token);
            var (tcp, dht, udp) = await MeasureTorrentServices(transport, token);
            return TorrentServiceSummary(tcp, dht, udp);
        }
        if (job.Kind == "usenet" && news is not null)
        {
            await using var session = await OpenNewsSession(transport, news, token);
            return "NNTP over TLS · Registration successful.";
        }
        if (job.Kind == "ftp")
        {
            var uri = Ftp.Parse(job.Url);
            await using var stream = await transport.OpenTarget(uri.IdnHost, uri.Port, token);
            return "FTP server accepts the TCP connection.";
        }
        if (account is not null)
            return $"Checked Premium Account {account.Name} Supports the hoster.";
        return await CheckLinkHeaders(transport, job.Url, token);
    }

    private static async Task<string> CheckLinkHeaders(Transport transport, string url, CancellationToken token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Head, WebUrl(url));
        using var reply = await transport.Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
        return $"Target responds with HTTP {(int)reply.StatusCode}.";
    }
}
