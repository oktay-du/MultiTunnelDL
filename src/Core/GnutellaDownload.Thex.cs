using System.Net;
using System.Xml;

namespace MultiTunnelDL.Core;

public sealed record GnutellaResumeVerification(long ReviewedBytes, long KeptBytes, string Outcome)
{
    public long DiscardedBytes => ReviewedBytes - KeptBytes;
}
public sealed record GnutellaThexTreeReceipt(string TigerRoot, string Source, string RootEvidence, int MessageBytes,
    string MessageSha256, long RangeBytes, int Ranges, int Depth);
public sealed record GnutellaThexStatus(string Phase, string TigerRoot, long VerifiedBytes, long? RangeBytes, string Detail)
{
    public GnutellaResumeVerification? Resume { get; init; }
    public GnutellaThexTreeReceipt? Tree { get; init; }
    public long? DiscardedRangeBytes { get; init; }
}

internal sealed class GnutellaThexCache(string? trustedRoot, long size)
{
    private GnutellaThex? tree;

    internal GnutellaThex? For(Gnutella.FileLink source) =>
        source.Size == size && trustedRoot is not null && trustedRoot.Equals(source.TigerRoot, StringComparison.OrdinalIgnoreCase)
            ? tree : null;

    internal void Remember(GnutellaThex? validated)
    {
        if (validated is not { } candidate || candidate.Size != size || trustedRoot is null ||
            !trustedRoot.Equals(candidate.Root, StringComparison.OrdinalIgnoreCase)) return;
        if (tree is null || candidate.RangeBytes < tree.RangeBytes) tree = candidate;
    }
}

internal static partial class GnutellaDownload
{
    private static async Task<GnutellaThex?> ReadThex(HttpClient client, Gnutella.FileLink source, string root,
        Action<GnutellaThexStatus>? report, CancellationToken token, Uri? address = null)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(12));
        report?.Invoke(new("requesting-tree", root, 0, null, "Gets the THEX hash tree at Filepeer."));
        try
        {
            var treeAddress = address ?? source.ThexUri;
            using var request = new HttpRequestMessage(HttpMethod.Get, treeAddress);
            request.Options.Set(Transport.NoRedirect, true);
            request.Headers.UserAgent.ParseAdd("MultiTunnelDL");
            request.Headers.Accept.ParseAdd(GnutellaThex.MediaType);
            request.Headers.AcceptEncoding.ParseAdd("identity");
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, deadline.Token);
            if (response.StatusCode != HttpStatusCode.OK)
            {
                report?.Invoke(new("tree-unavailable", root, 0, null, $"The file peer does not provide a THEX tree (HTTP) {(int)response.StatusCode})."));
                return null;
            }
            if (response.Content.Headers.ContentLength > GnutellaThex.MaximumMessageBytes ||
                response.Content.Headers.ContentEncoding.Any(encoding => !encoding.Equals("identity", StringComparison.OrdinalIgnoreCase)))
                throw new InvalidDataException(I18n.Diagnostic("THEX message is too large or uses a different coding.", "ace950f9836c"));
            await using var body = await response.Content.ReadAsStreamAsync(deadline.Token);
            byte[] message = await Torrent.ReadBounded(body, GnutellaThex.MaximumMessageBytes, deadline.Token);
            var tree = GnutellaThex.ReadDime(message, source.Size, root);
            var receipt = tree.DescribeMessage(message, treeAddress.GetComponents(UriComponents.SchemeAndServer, UriFormat.UriEscaped),
                source.TigerRoot is null ? "peer-header" : "search-hit");
            report?.Invoke(new("valid-tree", root, 0, tree.RangeBytes, "THEX tree matches the specified Tiger checksum.")
            { Tree = receipt });
            return tree with { Receipt = receipt };
        }
        catch (Exception error) when (!token.IsCancellationRequested &&
            error is IOException or InvalidDataException or XmlException or HttpRequestException or OperationCanceledException)
        {
            bool malformed = error is InvalidDataException or XmlException;
            report?.Invoke(new(malformed ? "invalid-tree" : "tree-unavailable", root, 0, null, malformed
                ? "The filepeer provides an invalid THEX tree." : "The THEX tree could not be retrieved."));
            return null;
        }
    }

    private static (Uri Address, string Root)? AdvertisedThex(HttpResponseMessage reply, Gnutella.FileLink source)
    {
        if (source.Peer is null || !reply.IsSuccessStatusCode || !reply.Headers.TryGetValues("X-Thex-URI", out var values)) return null;
        var entries = values.Take(2).ToArray();
        if (entries.Length != 1 || entries[0].Length > 1024) return null;
        string[] parts = entries[0].Split(';', 2, StringSplitOptions.TrimEntries);
        if (parts.Length != 2 || !Gnutella.ValidTigerRoot(parts[1]) ||
            source.TigerRoot is string expected && !expected.Equals(parts[1], StringComparison.OrdinalIgnoreCase)) return null;
        string path = parts[0];
        var origin = source.DownloadUri;
        if (!path.StartsWith('/') || path.StartsWith("//", StringComparison.Ordinal) || path.Contains('\\') ||
            path.Any(char.IsControl) || !Uri.TryCreate(origin, path, out var address) ||
            address.Scheme != origin.Scheme || address.Host != origin.Host || address.Port != origin.Port ||
            address.UserInfo.Length != 0 || address.Fragment.Length != 0) return null;
        return (address, parts[1].ToUpperInvariant());
    }

    private sealed class ThexRangeVerification(GnutellaThex tree, FileStream output, Action<GnutellaThexStatus>? report)
    {
        private long lastReport;
        private GnutellaResumeVerification? resume;
        internal long Verified { get; private set; }

        internal void Reset(long requestedOffset)
        {
            Verified = 0;
            lastReport = 0;
            if (requestedOffset == 0) return;
            resume = new(Math.Max(requestedOffset, resume?.ReviewedBytes ?? 0), 0, "peer-sent-full-file");
            report?.Invoke(new("resume-restarted", tree.Root, 0, tree.RangeBytes, "The peer delivers the entire file from the beginning.") { Resume = resume, Tree = tree.Receipt });
        }

        internal void ReportFullResponse() => report?.Invoke(new("resume-prefix-reused", tree.Root, Verified, tree.RangeBytes,
            "The peer delivers the entire file, and bytes already confirmed are preserved.") { Resume = resume, Tree = tree.Receipt });

        internal async Task Check(long available, bool restoring, CancellationToken token)
        {
            long before = Verified;
            while (Verified < tree.Size)
            {
                long bytes = Math.Min(tree.RangeBytes, tree.Size - Verified);
                if (available - Verified < bytes) break;
                output.Position = Verified;
                byte[] digest = await GnutellaThex.HashRegion(output, bytes, token);
                if (!tree.Matches((int)(Verified / tree.RangeBytes), digest))
                {
                    output.SetLength(Verified);
                    if (restoring) resume = new(available, Verified, "range-mismatch");
                    report?.Invoke(new(restoring ? "resume-trimmed" : "range-mismatch", tree.Root, Verified, tree.RangeBytes,
                        $"A file area from byte {Verified} It is not the same as the THEX tree.")
                    { Resume = resume, Tree = tree.Receipt, DiscardedRangeBytes = available - Verified });
                    if (!restoring) throw new PeerTransferException(I18n.Diagnostic("The peer has supplied a file range that is different from the THEX tree.", "258ae8e629b1"), code: "thex-range-mismatch");
                    return;
                }
                Verified += bytes;
            }
            output.Position = available;
            if (restoring && available > 0)
            {
                bool incompleteRange = available > Verified;
                resume = new(available, Verified, incompleteRange ? "partial-range" : "verified-prefix");
                if (incompleteRange) report?.Invoke(new("resume-trimmed", tree.Root, Verified, tree.RangeBytes,
                    "An incomplete file area is loaded again.") { Resume = resume, Tree = tree.Receipt });
            }
            if (Verified > before && (restoring || Verified == tree.Size || Verified - lastReport >= 1024 * 1024))
            {
                lastReport = Verified;
                report?.Invoke(new(Verified == tree.Size ? "ranges-verified" : "checking-ranges", tree.Root,
                    Verified, tree.RangeBytes, Verified == tree.Size ? "All Gnutella file areas are checked against THEX." :
                    "Gnutella file ranges are checked against THEX.") { Resume = resume, Tree = tree.Receipt });
            }
        }
    }
}
