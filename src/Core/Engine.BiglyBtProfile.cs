using System.Security.Cryptography;
using System.Text.Json;

namespace MultiTunnelDL.Core;

public sealed partial class Engine
{
    public const int BiglyBtProfileImportLimit = BiglyBtProfile.MaxImport;
    public const int BiglyBtProfileFileOverrideLimit = BiglyBtProfile.MaxFileOverrides;

    public static Task<BiglyBtProfilePreview> PreviewBiglyBtProfile(string path, int offset, int limit, CancellationToken token,
        string? expectedRevision = null) => BiglyBtProfile.Preview(path, offset, limit, token, expectedRevision);

    public static Task<BiglyBtProfileFiles> PreviewBiglyBtProfileFiles(BiglyBtProfileFileInput request, CancellationToken token) =>
        BiglyBtProfile.PreviewFiles(request, token);

    public static async Task<BiglyBtProfileSelectionPreview> ReviewBiglyBtProfileSelection(BiglyBtProfileQueueInput input, CancellationToken token) =>
        (await ReadBiglyBtProfileSelection(input, token)).Preview;

    private static async Task<(BiglyBtProfile.Entry[] Entries, BiglyBtProfileSelectionPreview Preview)> ReadBiglyBtProfileSelection(
        BiglyBtProfileQueueInput input, CancellationToken token)
    {
        string path = input.Path ?? throw new FormatException(I18n.Diagnostic("Specify a profile file.", "b7bb2b3ab231"));
        var selections = input.Entries ?? throw new FormatException(I18n.Diagnostic("Entries and revisions from the preview.", "0998089ddcce"));
        if (input.ExpectedSelectionRevision is { } expected && (expected.Length != 64 || !expected.All(Uri.IsHexDigit)))
            throw new FormatException(I18n.Diagnostic("Enter the version from the preview of the BiglyBT selection.", "9878517f5aff"));
        var prepared = await BiglyBtProfile.Prepare(path, selections, token, input.ExpectedProfileRevision);
        var rows = prepared.Entries.Select(entry => DescribeBiglyBtProfileSelection(entry, input.UseSavedDestinations)).ToArray();
        var material = new
        {
            Path = System.IO.Path.GetFullPath(path), prepared.ProfileRevision, input.UseSavedDestinations,
            Choices = selections.Select(item => item with { FileOverrides = item.FileOverrides?.OrderBy(change => change?.Index ?? -1).ToArray() }),
            Rows = rows, prepared.Issues
        };
        string revision = Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(material, Storage.Json)));
        if (input.ExpectedSelectionRevision is { } claimed && !revision.Equals(claimed, StringComparison.OrdinalIgnoreCase))
            throw new BiglyBtProfileSelectionChangedException(revision);
        return (prepared.Entries, new(prepared.FileName, prepared.ProfileRevision, revision, rows, prepared.Issues));
    }

    private static BiglyBtProfileSelectionRow DescribeBiglyBtProfileSelection(BiglyBtProfile.Entry entry, bool useSaved)
    {
        var selection = entry.Selection?.ToHashSet();
        var chosen = entry.Files!.Files.Where(file => selection?.Contains(file.Index) != false).ToArray();
        return new(entry.View.Index, entry.View.Name, entry.View.InfoHash, entry.I2pOnly ? "i2p" : "public",
            chosen.Length, chosen.Sum(file => file.Length), useSaved ? entry.SavedFolder : null, useSaved ? entry.SavedName : null,
            entry.View.PeerSources, entry.View.Revision!);
    }

    public async Task<DownloadImportAnalysis> PrepareBiglyBtProfile(string path, BiglyBtProfileSelection[] selection,
        bool useSavedDestinations, CancellationToken token, string? expectedRevision = null, string? expectedSelectionRevision = null)
    {
        var prepared = await ReadBiglyBtProfileSelection(new(path, selection, useSavedDestinations, expectedRevision, expectedSelectionRevision), token);
        List<DownloadDraft> drafts = [];
        foreach (var entry in prepared.Entries)
        {
            token.ThrowIfCancellationRequested();
            var draft = PrepareMetadata(entry.Metainfo!, entry.View.Name, torrent: true, forceI2p: entry.I2pOnly,
                preferV2: entry.PreferV2);
            if (entry.View.Category is { } category) draft.SetInferredCategory(category, "biglybt-profile");
            if (entry.Selection is { } files) draft.SelectTorrentFiles(entry.Files!, files);
            draft.Job.SearchSource = "Vuze / BiglyBT";
            draft.Job.BiglyBtProfile = new(prepared.Preview.FileName, entry.View.Index, prepared.Preview.ProfileRevision, entry.View.Revision!,
                entry.I2pOnly ? "i2p" : "public", entry.View.MetadataSource,
                useSavedDestinations && (entry.SavedFolder is not null || entry.SavedName is not null))
            { FileOverrides = entry.FileOverrides };
            draft.Job.TorrentPeerSources = entry.View.PeerSources;
            draft.ImportedOptions = new(Folder: useSavedDestinations ? entry.SavedFolder : null,
                NamePattern: useSavedDestinations ? entry.SavedName : null, Comment: entry.Comment,
                StartPaused: true, AutoExtractZip: false, DestinationPolicy: "rename");
            drafts.Add(draft);
        }
        return new([.. drafts], prepared.Preview.Issues);
    }

    public Task<object> QueueBiglyBtProfile(BiglyBtProfileQueueInput input, CancellationToken token) =>
        QueueBiglyBtProfile(input.Path ?? throw new FormatException(I18n.Diagnostic("Specify a profile file.", "b7bb2b3ab231")),
            input.Entries ?? throw new FormatException(I18n.Diagnostic("Entries and revisions from the preview.", "0998089ddcce")),
            input.UseSavedDestinations, token, input.ExpectedProfileRevision, input.ExpectedSelectionRevision);

    public async Task<object> QueueBiglyBtProfile(string path, BiglyBtProfileSelection[] selection,
        bool useSavedDestinations, CancellationToken token, string? expectedRevision = null, string? expectedSelectionRevision = null)
    {
        var staged = await PrepareBiglyBtProfile(path, selection, useSavedDestinations, token, expectedRevision, expectedSelectionRevision);
        token.ThrowIfCancellationRequested();
        object result = staged.Downloads.Length == 0 ? new { added = Array.Empty<string>(), duplicates = 0 } :
            QueuePreparedDownloads(staged.Downloads, new string?[staged.Downloads.Length], new(StartPaused: true, UseRules: false));
        return new { queue = result, staged.Issues };
    }
}
