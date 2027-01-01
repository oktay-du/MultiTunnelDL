using System.Security.Cryptography;
using System.Text.Json;

namespace MultiTunnelDL.Core;

public sealed record SearchRunLegacyInput(string? Id, long? Revision, int? Index, string? Destination, int SourceIndex = 0,
    string? Sha256 = null, bool RequireFullHash = false, int[]? AlternateSourceIndices = null, string? ExpectedRevision = null);
public sealed record SearchRunLegacyPlan(SearchRunOrigin Origin, string Protocol, string Revision,
    OpenNapDownloadPreview? OpenNap = null, WinMxWpnDownloadPreview? WinMx = null);
public sealed record SearchRunLegacyDownload(SearchRunOrigin Origin, string Protocol, string Revision,
    OpenNapDownload? OpenNap = null, WinMxWpnDownload? WinMx = null);
public sealed class SearchRunLegacyChangedException(string currentRevision) : IOException(
    "The confirmed selection of the legacy retrieval has changed.")
{
    public string CurrentRevision { get; } = currentRevision;
}

public sealed partial class Engine
{
    private sealed record ReviewedSearchRunLegacy(SearchRunLegacyPlan Plan, OpenNapDownloadInput? OpenNap, WinMxWpnDownloadInput? WinMx);

    public SearchRunLegacyPlan PlanSearchRunLegacy(SearchRunLegacyInput input) => ReviewSearchRunLegacy(input).Plan;

    public async Task<SearchRunLegacyDownload> DownloadSearchRunLegacy(SearchRunLegacyInput input, CancellationToken token)
    {
        if (input.ExpectedRevision is not { Length: 64 } expected || !expected.All(char.IsAsciiHexDigit))
            throw new FormatException(I18n.Diagnostic("Enter the 64-digit confirmation from the Legacy retrieval preview.", "93c1a1108442"));
        var reviewed = ReviewSearchRunLegacy(input);
        var plan = reviewed.Plan;
        if (!string.Equals(expected, plan.Revision, StringComparison.OrdinalIgnoreCase))
            throw new SearchRunLegacyChangedException(plan.Revision);
        return reviewed.OpenNap is { } openNap
            ? new(plan.Origin, plan.Protocol, plan.Revision, OpenNap: await DownloadSelectedOpenNapCore(openNap, token, null, plan.Origin))
            : new(plan.Origin, plan.Protocol, plan.Revision, WinMx: await DownloadWinMxWpnCore(reviewed.WinMx!, token, plan.Origin));
    }

    private ReviewedSearchRunLegacy ReviewSearchRunLegacy(SearchRunLegacyInput input)
    {
        if (string.IsNullOrWhiteSpace(input.Id) || input.Revision is not long version || input.Index is not int index)
            throw new FormatException(I18n.Diagnostic("Enter search run, hit and hit index.", "a018342ba3c1"));
        var selection = FindSearchRunHit(input.Id, version, index, input.SourceIndex);
        var hit = selection.Source;
        var origin = new SearchRunOrigin(selection.Id, selection.Revision, selection.Index, selection.SourceIndex, hit.Source);
        var alternateIndices = input.AlternateSourceIndices ?? [];
        if (alternateIndices.Length > 7 || alternateIndices.Contains(input.SourceIndex) ||
            alternateIndices.Distinct().Count() != alternateIndices.Length)
            throw new FormatException(I18n.Diagnostic("Provide up to seven different alternative source indices.", "cbe754b1f85f"));
        if (hit.OpenNapPeer is { ListenerId: not null } own)
        {
            if (alternateIndices.Length > 0) throw new FormatException(I18n.Diagnostic("The OpenNap call takes over exactly the selected source.", "9ac4ca471a63"));
            var request = new OpenNapDownloadInput(own, input.Destination, RequireFullHash: input.RequireFullHash, ExpectedSha256: input.Sha256);
            var preview = PreviewOpenNapDownload(request);
            var plan = new SearchRunLegacyPlan(origin, "opennap", Bind("opennap", preview.Revision), OpenNap: preview);
            return new(plan, request with { ExpectedRevision = preview.Revision }, null);
        }
        if (hit.WinMxPeer is { } wpn)
        {
            if (input.RequireFullHash && input.Sha256 is null)
                throw new FormatException(I18n.Diagnostic("For a binding WPN full check, specify the expected SHA-256 checksum.", "72a6fd08ea21"));
            var alternatives = alternateIndices.Select(i => FindSearchRunHit(selection.Id, version, index, i).Source.WinMxPeer ??
                throw new FormatException(I18n.Diagnostic("Choose only WinMX alternatives from the same hit group.", "a12e840c0e0c"))).ToArray();
            var request = new WinMxWpnDownloadInput(wpn, input.Destination, input.Sha256, alternatives);
            var preview = PreviewWinMxWpnDownload(request);
            var plan = new SearchRunLegacyPlan(origin, "winmx-wpn", Bind("winmx-wpn", preview.Revision), WinMx: preview);
            return new(plan, null, request with { ExpectedRevision = preview.Revision });
        }
        throw new FormatException(I18n.Diagnostic("Select a WinMX hit or hit from your own OpenNap server.", "4bb00a5e5598"));

        string Bind(string protocol, string protocolRevision) => Convert.ToHexStringLower(SHA256.HashData(
            JsonSerializer.SerializeToUtf8Bytes(new { protocol, origin, alternateIndices, protocolRevision }, Storage.Json)));
    }
}
