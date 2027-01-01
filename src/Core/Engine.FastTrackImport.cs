namespace MultiTunnelDL.Core;

public sealed record FastTrackImportInput(string? Path, string? ExpectedSha256, int[]? Entries);
public sealed record FastTrackImportEntry(int Index, string Format, string? Name, long? Size, string Hash, string? DownloadLink);
public sealed record FastTrackImportPreview(string FileName, string Format, string DigestScope, string Sha256,
    int ReviewedBytes, FastTrackImportEntry[] Entries, FastTrackPreviewIssue[] Issues, int? StoredSources = null, int? StoredRanges = null);
public sealed record FastTrackImportOrigin(string Format, string FileName, string DigestScope, string Sha256, int Entry);
public sealed class FastTrackImportChangedException(string currentSha256) : IOException(
    "The FastTrack file you selected has changed, and first open the new preview.")
{
    public string CurrentSha256 { get; } = currentSha256;
}

public sealed partial class Engine
{
    public static async Task<FastTrackImportPreview> PreviewFastTrackImport(string path, CancellationToken token)
    {
        string file = Path.GetFileName(path);
        if (Path.GetExtension(path).Equals(".dat", StringComparison.OrdinalIgnoreCase))
        {
            var dat = await FastTrackDat.PreviewFile(path, token);
            return new(file, "kazaa-dat", "dat-metadata-and-footer", dat.MetadataSha256!, dat.MetadataBytes + FastTrackDat.FooterSize,
                dat.Hashes.Select((hash, index) => new FastTrackImportEntry(index, "kazaa-dat", dat.FileName ?? file, dat.Size, hash,
                    FastTrackSource.LinkForPreview(hash, dat.Size, dat.FileName))).ToArray(), [], dat.SourceCount, dat.ChunkCount);
        }
        var export = await FastTrackLink.PreviewExportFile(path, token);
        return new(file, "ksig-export", "whole-file", export.Sha256!, export.FileBytes!.Value,
            export.Entries.Select((entry, index) => new FastTrackImportEntry(index, entry.Format, entry.FileName, entry.Size, entry.HashHex,
                entry.DownloadLink)).ToArray(), export.Issues);
    }

    public static async Task<DownloadInput[]> PrepareFastTrackImport(FastTrackImportInput input, CancellationToken token)
    {
        if (input.Path is not { Length: > 0 } path || input.ExpectedSha256 is not { Length: 64 } expected || !expected.All(char.IsAsciiHexDigit))
            throw new FormatException(I18n.Diagnostic("Enter the original file and SHA-256 checksum from the FastTrack preview.", "9c5992d58dc0"));
        if (input.Entries is not { Length: >= 1 and <= 500 } entries || entries.Any(index => index < 0) ||
            entries.Distinct().Count() != entries.Length)
            throw new FormatException(I18n.Diagnostic("Choose up to 500 different entries from the FastTrack preview.", "2d052af298be"));
        var preview = await PreviewFastTrackImport(path, token);
        if (!string.Equals(preview.Sha256, expected, StringComparison.OrdinalIgnoreCase))
            throw new FastTrackImportChangedException(preview.Sha256);
        return entries.Select(index =>
        {
            if (index >= preview.Entries.Length || preview.Entries[index].DownloadLink is not { } link)
                throw new FormatException(I18n.Diagnostic("At least one of the selected FastTrack entries cannot be adopted.", "f374764eef85"));
            return new DownloadInput(link, Kind: "fasttrack")
            { FastTrackImport = new(preview.Format, preview.FileName, preview.DigestScope, preview.Sha256, index) };
        }).ToArray();
    }

    public async Task<object> QueueFastTrackImport(FastTrackImportInput input, CancellationToken token)
    {
        var selected = await PrepareFastTrackImport(input, token);
        var drafts = await PrepareDownloads(selected, token);
        token.ThrowIfCancellationRequested();
        return QueuePreparedDownloads(drafts, new string?[drafts.Length], new(StartPaused: true));
    }
}
