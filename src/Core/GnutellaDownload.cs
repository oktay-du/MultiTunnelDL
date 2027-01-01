using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;

namespace MultiTunnelDL.Core;

internal static partial class GnutellaDownload
{
    internal sealed class PeerTransferException(string message, Exception? inner = null, bool canRetryFromStart = false,
        string code = "peer-error", int? httpStatus = null) : IOException(message, inner)
    {
        internal bool CanRetryFromStart { get; } = canRetryFromStart;
        internal string Code { get; } = code;
        internal int? HttpStatus { get; } = httpStatus;
    }

    internal sealed class CallbackPathRetry(bool preferIndexed, Exception? inner = null)
        : IOException(I18n.Diagnostic("For the alternative Gnutella file path, a new GIV is required.", "aab5f72ef5c7"), inner)
    {
        internal bool PreferIndexed { get; } = preferIndexed;
    }

    private sealed class CallbackConsumed : IOException
    {
        internal CallbackConsumed() : base("The unique Gnutella return connection is over.") { }
    }

    internal static HttpClient UseCallback(Stream callback)
    {
        Stream? available = callback;
        return Transport.Http(connect: (context, token) =>
        {
            token.ThrowIfCancellationRequested();
            if (context.DnsEndPoint.Host != Gnutella.CallbackHost || context.DnsEndPoint.Port != 80)
                throw new IOException(I18n.Diagnostic("The HTTP job does not belong to the Gnutella back connection.", "d4b42f7aa61f"));
            return ValueTask.FromResult(Interlocked.Exchange(ref available, null) ?? throw new CallbackConsumed());
        });
    }

    internal static async Task<string> Save(HttpClient http, Gnutella.FileLink source, string staging,
        Action<long, long?> progress, DownloadPacer pacer, CancellationToken token, Action<long, int>? payload = null,
        bool preferIndexed = false, bool allowAlternatePath = true, Action<GnutellaThexStatus>? reportThex = null,
        GnutellaThexCache? thexCache = null, Action<int>? skipVerifiedPrefix = null, RangeDonor? donor = null)
    {
        try
        {
            if ((File.GetAttributes(staging) & FileAttributes.ReparsePoint) != 0)
                throw new IOException(I18n.Diagnostic("The Gnutella part file shall not be a redirection point.", "5e863f4f0833"));
        }
        catch (FileNotFoundException) { }
        await using var output = new FileStream(staging, FileMode.OpenOrCreate, FileAccess.ReadWrite,
            FileShare.None, 65536, FileOptions.Asynchronous);
        if (output.Length > source.Size) output.SetLength(0);
        long offset = output.Length;
        var tree = thexCache?.For(source);
        if (tree is not null)
            reportThex?.Invoke(new("tree-reused", tree.Root, 0, tree.RangeBytes, "Use the already confirmed THEX tree again.")
            { Tree = tree.Receipt });
        else if (source.TigerRoot is string root && source.Peer is not null && offset < source.Size)
        {
            tree = await ReadThex(http, source, root, reportThex, token);
            thexCache?.Remember(tree);
        }
        var rangeVerification = tree is null ? null : new ThexRangeVerification(tree, output, reportThex);
        if (rangeVerification is not null)
        {
            await rangeVerification.Check(offset, restoring: true, token);
            offset = rangeVerification.Verified;
            output.SetLength(offset);
        }
        if(donor!=null && tree!=null && rangeVerification!=null && source.TigerRoot is {} pinned)
        {
            long next=await donor.Thex(output,offset,tree,pinned,token);
            if(next>offset)
            {
                await rangeVerification.Check(next,restoring:true,token);
                offset=rangeVerification.Verified;
                progress(offset,source.Size);
            }
        }
        if (offset < source.Size || source.Size == 0)
        {
            using var operation = CancellationTokenSource.CreateLinkedTokenSource(token);
            operation.CancelAfter(TimeSpan.FromSeconds(30));
            using var firstReply = await RequestPeer(operation.Token);
            HttpResponseMessage? retry = null;
            if (rangeVerification is null && AdvertisedThex(firstReply, source) is { } advertised &&
                (source.TigerRoot is null || advertised.Address != source.ThexUri))
            {
                operation.CancelAfter(Timeout.InfiniteTimeSpan);
                tree = await ReadThex(http, source, advertised.Root, reportThex, token, advertised.Address);
                if (tree is not null)
                {
                    thexCache?.Remember(tree);
                    rangeVerification = new(tree, output, reportThex);
                    if (firstReply.StatusCode == HttpStatusCode.PartialContent)
                    {
                        await rangeVerification.Check(offset, restoring: true, token);
                        if (rangeVerification.Verified != offset)
                        {
                            offset = rangeVerification.Verified;
                            output.SetLength(offset);
                            firstReply.Dispose();
                            operation.CancelAfter(TimeSpan.FromSeconds(30));
                            retry = await RequestPeer(operation.Token);
                        }
                    }
                }
                operation.CancelAfter(TimeSpan.FromSeconds(30));
            }
            using var adjustedReply = retry;
            var reply = adjustedReply ?? firstReply;
            long skip = 0;
            if (reply.StatusCode == HttpStatusCode.PartialContent && offset > 0)
            {
                var range = reply.Content.Headers.ContentRange;
                if (range is not { Unit: "bytes" } || range.From != offset || range.To != source.Size - 1 || range.Length != source.Size)
                    throw new PeerTransferException(I18n.Diagnostic("The Gnutella peer reports a different byte range.", "fc42e9e4b817"), code: "range-mismatch");
            }
            else if (reply.StatusCode == HttpStatusCode.OK)
            {
                if (offset > 0 && source.TigerRoot is not null && rangeVerification?.Verified == offset)
                {
                    skip = offset;
                    rangeVerification.ReportFullResponse();
                }
                else
                {
                    rangeVerification?.Reset(offset);
                    offset = 0;
                }
            }
            else throw new PeerTransferException($"{I18n.Diagnostic("The Gnutella peer does not provide a file (HTTP)", "66c3c625a3c2")} {(int)reply.StatusCode}).",
                code: "peer-http-status", httpStatus: (int)reply.StatusCode);
            long remaining = source.Size - offset + skip;
            if (reply.Content.Headers.ContentEncoding.Any(encoding => !encoding.Equals("identity", StringComparison.OrdinalIgnoreCase)) ||
                reply.Content.Headers.ContentLength is long length && length != remaining)
                throw new PeerTransferException(I18n.Diagnostic("The Gnutella peer reports a different file size or coding.", "37c26ae8f328"), code: "entity-mismatch");
            output.SetLength(offset);
            output.Position = offset;
            progress(offset, source.Size);
            await using var input = await reply.Content.ReadAsStreamAsync(operation.Token);
            var buffer = new byte[65536];
            while (remaining > 0)
            {
                operation.CancelAfter(TimeSpan.FromSeconds(45));
                int read = await ReadPeer(input, buffer.AsMemory(0, (int)Math.Min(remaining, pacer.ReadSize(buffer.Length))), operation.Token);
                operation.CancelAfter(Timeout.InfiniteTimeSpan);
                if (read == 0) throw new PeerTransferException(I18n.Diagnostic("The Gnutella peer has terminated the file prematurely.", "9001b6ead9ef"), code: "truncated");
                await pacer.Pace(read, token);
                int skipped = (int)Math.Min(skip, read);
                skip -= skipped;
                remaining -= read;
                if (skipped > 0) skipVerifiedPrefix?.Invoke(skipped);
                int write = read - skipped;
                if (write == 0) continue;
                long position = output.Position;
                await output.WriteAsync(buffer.AsMemory(skipped, write), token);
                payload?.Invoke(position, write);
                if (rangeVerification is not null)
                    await rangeVerification.Check(output.Position, restoring: false, token);
                progress(output.Position, source.Size);
            }
            operation.CancelAfter(TimeSpan.FromSeconds(10));
            if (await ReadPeer(input, buffer.AsMemory(0, 1), operation.Token) != 0)
            {
                output.SetLength(source.TigerRoot is not null ? rangeVerification?.Verified ?? 0 : 0);
                throw new PeerTransferException(I18n.Diagnostic("The Gnutella peer sent additional bytes.", "f623b04e2914"), code: "extra-bytes");
            }
        }
        output.Position = 0;
        byte[] actual;
        if (source.TigerRoot is string expectedRoot && (rangeVerification is null || source.Size == 0))
        {
            reportThex?.Invoke(new("checking-file", expectedRoot, 0, null, "Checks the Tiger hash of the complete file."));
            using var sha1 = IncrementalHash.CreateHash(HashAlgorithmName.SHA1);
            byte[] actualRoot = await GnutellaThex.HashRegion(output, source.Size, token, sha1);
            if (!Gnutella.EncodeTigerRoot(actualRoot).Equals(expectedRoot, StringComparison.OrdinalIgnoreCase))
            {
                output.SetLength(0);
                reportThex?.Invoke(new("file-mismatch", expectedRoot, 0, null, "The Tiger checksum of the file is different."));
                throw new PeerTransferException(I18n.Diagnostic("The loaded file differs from the Tiger checksum.", "91534e542d58"),
                    canRetryFromStart: offset > 0, code: "tiger-mismatch");
            }
            actual = sha1.GetHashAndReset();
            reportThex?.Invoke(new("file-verified", expectedRoot, source.Size, null, "Tiger hash of the complete file is checked."));
        }
        else actual = await SHA1.HashDataAsync(output, token);
        if (!CryptographicOperations.FixedTimeEquals(actual, Convert.FromHexString(source.Digest)))
        {
            output.SetLength(0);
            throw new PeerTransferException(I18n.Diagnostic("The loaded file differs from the SHA-1 checksum of the Gnutella hit.", "3e10d7157c59"),
                canRetryFromStart: offset > 0, code: "sha1-mismatch");
        }
        return Engine.SanitizeFileName(source.Name);

        async Task<HttpResponseMessage> RequestPeer(CancellationToken cancellation)
        {
            var legacy = source.PushId is not null && source.Index == 0 ? null : source.LegacyDownloadUri;
            var urn = source.DownloadUri;
            var initial = preferIndexed && legacy is not null ? legacy : urn;
            var alternate = initial == legacy ? urn : legacy;
            var reply = await Request(initial, cancellation);
            if (!allowAlternatePath || alternate is null || reply.StatusCode is not
                (HttpStatusCode.BadRequest or HttpStatusCode.NotFound or HttpStatusCode.MethodNotAllowed or HttpStatusCode.NotImplemented))
                return reply;
            bool needsGiv = source.PushId is not null && reply.Headers.ConnectionClose == true;
            reply.Dispose();
            if (needsGiv) throw new CallbackPathRetry(alternate == legacy);
            try { return await Request(alternate, cancellation); }
            catch (HttpRequestException error) when (!cancellation.IsCancellationRequested && error.GetBaseException() is CallbackConsumed)
            {
                throw new CallbackPathRetry(alternate == legacy, error);
            }
        }

        async Task<HttpResponseMessage> Request(Uri address, CancellationToken cancellation)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, address);
            request.Options.Set(Transport.NoRedirect, true);
            request.Headers.UserAgent.ParseAdd("MultiTunnelDL");
            request.Headers.AcceptEncoding.ParseAdd("identity");
            if (offset > 0) request.Headers.Range = new RangeHeaderValue(offset, source.Size - 1);
            return await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellation);
        }
    }

    private static async ValueTask<int> ReadPeer(Stream stream, Memory<byte> buffer, CancellationToken token)
    {
        try { return await stream.ReadAsync(buffer, token); }
        catch (IOException error) { throw new PeerTransferException(I18n.Diagnostic("The Gnutella source was separated while reading.", "ceb541bbcfda"), error, code: "peer-disconnected"); }
    }
}
