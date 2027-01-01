using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using MultiTunnelDL.Core;

internal static class GnutellaThexOfflineChecks
{
    internal static async Task Run(string directory)
    {
        var digest = new byte[24];
        Tiger192.Hash([], digest);
        if (Convert.ToHexString(digest) != "3293AC630C13F0245F92BBB1766E16167A4E58492DDE73F3")
            throw new InvalidOperationException("Tiger must match the public empty-message vector.");
        foreach (var vector in new[]
        {
            (Data: Array.Empty<byte>(), Root: "LWPNACQDBZRYXW3VHJVCJ64QBZNGHOHHHZWCLNQ"),
            (Data: new byte[] { 0 }, Root: "VK54ZIEEVTWNAUI5D5RDFIL37LX2IQNSTAXFKSA"),
            (Data: Enumerable.Repeat((byte)'A', 1024).ToArray(), Root: "L66Q4YVNAFWVS23X2HJIRA5ZJ7WXR3F26RSASFA"),
            (Data: Enumerable.Repeat((byte)'A', 1025).ToArray(), Root: "PZMRYHGY6LTBEH63ZWAHDORHSYTLO4LEFUIKHWY")
        })
        {
            using var stream = new MemoryStream(vector.Data);
            var expected = await GnutellaThex.Build(stream, stream.Length, default);
            if (expected.Root != vector.Root ||
                GnutellaThex.ReadDime(expected.WriteDime(), stream.Length, vector.Root).Root != vector.Root)
                throw new InvalidOperationException("The serialized tree must preserve the published TTH vector.");
        }

        byte[] bytes = new byte[3057];
        for (int index = 0; index < bytes.Length; index++) bytes[index] = (byte)(index % 251);
        using var payload = new MemoryStream(bytes);
        var tree = await GnutellaThex.Build(payload, payload.Length, default);
        byte[] message = tree.WriteDime();
        byte[] altered = [.. message];
        altered[^1] ^= 1;
        try
        {
            _ = GnutellaThex.ReadDime(altered, bytes.LongLength, tree.Root);
            throw new InvalidOperationException("Modified THEX nodes must be rejected.");
        }
        catch (InvalidDataException) { }

        var source = new Gnutella.FileLink(new IPEndPoint(IPAddress.Parse("8.8.4.4"), 6346), "fixture.bin",
            bytes.Length, Gnutella.EncodeSha1(SHA1.HashData(bytes)), TigerRoot: tree.Root);
        if (Gnutella.Parse(source.Link) != source)
            throw new InvalidOperationException("Bitprint links must retain both SHA-1 and TTH.");
        string staging = Path.Combine(directory, ".dna-thex-resume.part");
        byte[] partial = bytes[..2100];
        partial[1500] ^= 1;
        await File.WriteAllBytesAsync(staging, partial);
        using var client = new HttpClient(new ThexPeer(message, bytes, 1024));
        using var rate = new DownloadPacer();
        List<GnutellaThexStatus> evidence = [];
        var thexCache = new GnutellaThexCache(tree.Root, bytes.Length);
        await GnutellaDownload.Save(client, source, staging, (_, _) => { }, rate, default, reportThex: evidence.Add, thexCache: thexCache);
        if (!(await File.ReadAllBytesAsync(staging)).AsSpan().SequenceEqual(bytes) ||
            !evidence.Any(item => item is { Phase: "resume-trimmed", VerifiedBytes: 1024, DiscardedRangeBytes: 1076 }) ||
            evidence.LastOrDefault() is not { Phase: "ranges-verified", Resume: { ReviewedBytes: 2100, KeptBytes: 1024, Outcome: "range-mismatch" },
                Tree: { RootEvidence: "search-hit", Source: "http://8.8.4.4:6346" } treeProof } ||
            treeProof.MessageBytes != message.Length || treeProof.MessageSha256 != Convert.ToHexString(SHA256.HashData(message)))
            throw new InvalidOperationException("A bad resume range must be replaced while the previously verified range is kept.");

        await File.WriteAllBytesAsync(staging, partial);
        using var alternate = new HttpClient(new ThexPeer(message, bytes, 1024, forbidThex: true));
        evidence.Clear();
        await GnutellaDownload.Save(alternate, source, staging, (_, _) => { }, rate, default, reportThex: evidence.Add, thexCache: thexCache);
        if (!(await File.ReadAllBytesAsync(staging)).SequenceEqual(bytes) ||
            !evidence.Any(item => item is { Phase: "tree-reused", Tree.RootEvidence: "search-hit" }) || evidence.Last().VerifiedBytes != bytes.Length ||
            thexCache.For(source with { TigerRoot = null }) is not null || thexCache.For(source with { Size = source.Size + 1 }) is not null)
            throw new InvalidOperationException("Alternates must reuse only the confirmed tree for this content and revalidate partial bytes.");

        await File.WriteAllBytesAsync(staging, partial);
        using (var full = new HttpClient(new ThexPeer(message, bytes, 1024, forbidThex: true, sendFullFile: true)))
        {
            long skipped = 0, written = 0;
            await GnutellaDownload.Save(full, source, staging, (_, _) => { }, rate, default,
                payload: (_, count) => written += count, thexCache: thexCache, skipVerifiedPrefix: count => skipped += count);
            if (skipped != 1024 || written != bytes.Length - 1024 || !(await File.ReadAllBytesAsync(staging)).SequenceEqual(bytes))
                throw new InvalidOperationException("A peer returning the full file must not replace the verified local prefix.");
        }
        await File.WriteAllBytesAsync(staging, partial);
        using var advertised = new HttpClient(new ThexPeer(message, bytes, 1024, tree.Root));
        evidence.Clear();
        await GnutellaDownload.Save(advertised, source with { TigerRoot = null }, staging, (_, _) => { }, rate, default,
            reportThex: evidence.Add);
        if (!(await File.ReadAllBytesAsync(staging)).AsSpan().SequenceEqual(bytes) ||
            evidence.LastOrDefault() is not { Phase: "ranges-verified", VerifiedBytes: 3057, Tree.RootEvidence: "peer-header" })
            throw new InvalidOperationException("An advertised THEX tree should work with a SHA-1-only hit and resume from a checked range.");

        await File.WriteAllBytesAsync(staging, bytes[..1024]);
        using var extraBytes = new HttpClient(new ThexPeer(message, bytes, 1024, forbidThex: true, addExtraByte: true));
        try
        {
            await GnutellaDownload.Save(extraBytes, source, staging, (_, _) => { }, rate, default, thexCache: thexCache);
            throw new InvalidOperationException("The overlong peer response was accepted.");
        }
        catch (GnutellaDownload.PeerTransferException error) when (error.Code == "extra-bytes") { }
        if (!(await File.ReadAllBytesAsync(staging)).SequenceEqual(bytes))
            throw new InvalidOperationException("A malformed response cannot destroy already trusted THEX ranges.");

        var local = new GnutellaShare("fixture", staging, source.Name, source.Size, source.Sha1);
        var published = await GnutellaShareFiles.Open(local, 1, default);
        await using (published)
        {
            byte[] request = Encoding.ASCII.GetBytes($"GET /uri-res/N2X?urn:sha1:{source.Sha1};{tree.Root} HTTP/1.1\r\nHost: fixture\r\n\r\n");
            using var read = new MemoryStream(request);
            using var write = new MemoryStream();
            using var wire = new FeatureBatchChecks.DuplexFixture(read, write);
            GnutellaUploadReceipt? receipt = null;
            await Gnutella.ServeShare(wire, [published], rate, _ => { }, _ => { }, default, report => receipt = report);
            byte[] response = write.ToArray();
            int start = response.AsSpan().IndexOf("\r\n\r\n"u8);
            if (!response.AsSpan().StartsWith("HTTP/1.1 200 OK\r\n"u8) || start < 0 ||
                GnutellaThex.ReadDime(response[(start + 4)..], source.Size, tree.Root).Root != tree.Root ||
                receipt is not { Kind: "thex", Outcome: "sent", Offset: 0, Id.Length: 32, HttpStatus: 200, HeadersSent: true,
                    Tree: { Source: "local-share" } uploadProof } ||
                receipt.BytesSent != response.Length - start - 4 || uploadProof.MessageBytes != receipt.BytesSent ||
                uploadProof.MessageSha256 != Convert.ToHexString(SHA256.HashData(response.AsSpan(start + 4))))
                throw new InvalidOperationException("A shared file must serve and account for the Tiger tree at its advertised N2X address.");

            byte[] range = Encoding.ASCII.GetBytes($"GET /uri-res/N2R?urn:sha1:{source.Sha1} HTTP/1.1\r\nHost: fixture\r\nRange: bytes=2-5\r\n\r\n");
            using var rangeReply = new MemoryStream();
            using var rangeWire = new FeatureBatchChecks.DuplexFixture(new MemoryStream(range), rangeReply);
            await Gnutella.ServeShare(rangeWire, [published], rate, _ => { }, _ => { }, default, report => receipt = report);
            if (!rangeReply.ToArray().AsSpan().StartsWith("HTTP/1.1 206 Partial Content"u8) ||
                receipt is not { Kind: "file-range", Offset: 2, RequestedBytes: 4, BytesSent: 4, Outcome: "sent", HttpStatus: 206 })
                throw new InvalidOperationException("A Gnutella content range must be counted separately from verification bytes.");
            byte[] rejected = Encoding.ASCII.GetBytes($"GET /uri-res/N2R?urn:sha1:{source.Sha1} HTTP/1.1\r\nHost: fixture\r\nRange: bytes=999999-\r\n\r\n");
            using var rejectedReply = new MemoryStream();
            using var rejectedWire = new FeatureBatchChecks.DuplexFixture(new MemoryStream(rejected), rejectedReply);
            await Gnutella.ServeShare(rejectedWire, [published], rate, _ => { }, _ => { }, default, report => receipt = report);
            if (!rejectedReply.ToArray().AsSpan().StartsWith("HTTP/1.1 416 Range Not Satisfiable"u8) ||
                receipt is not { Kind: "file-range", HttpStatus: 416, HeadersSent: true, BytesSent: 0, Outcome: "range-rejected" })
                throw new InvalidOperationException("A rejected range needs an HTTP receipt without counting file bytes.");
        }
    }

    private sealed class ThexPeer(byte[] tree, byte[] file, int offset, string? advertisedRoot = null, bool forbidThex = false,
        bool addExtraByte = false, bool sendFullFile = false) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (!request.Options.TryGetValue(Transport.NoRedirect, out bool noRedirect) || !noRedirect ||
                request.RequestUri?.Host != "8.8.4.4")
                throw new InvalidOperationException("THEX must stay on the selected file peer without redirects.");
            if (request.RequestUri.AbsolutePath == (advertisedRoot is null ? "/uri-res/N2X" : "/thex"))
            {
                if (forbidThex) throw new InvalidOperationException("The already confirmed THEX tree must be reused.");
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(tree) });
            }
            var requested = request.Headers.Range?.Ranges.Single();
            if (advertisedRoot is not null && requested is { From: 2100, To: 3056 })
            {
                var first = RangeResponse(2100);
                first.Headers.TryAddWithoutValidation("X-Thex-URI", $"/thex;{advertisedRoot}");
                return Task.FromResult(first);
            }
            if (requested?.From != offset || requested.To != file.Length - 1)
                throw new InvalidOperationException("The resumed request must start at the last verified leaf.");
            return Task.FromResult(sendFullFile ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(file) }
                : RangeResponse(offset));
        }

        private HttpResponseMessage RangeResponse(int start)
        {
            var content = new ByteArrayContent(addExtraByte ? [.. file[start..], 0] : file[start..]);
            if (addExtraByte) content.Headers.ContentLength = file.Length - start;
            content.Headers.ContentRange = new ContentRangeHeaderValue(start, file.Length - 1, file.Length);
            return new(HttpStatusCode.PartialContent) { Content = content };
        }
    }
}
