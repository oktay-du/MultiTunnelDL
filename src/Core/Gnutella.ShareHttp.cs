using System.Globalization;
using System.Net.Http.Headers;
using System.Text;

namespace MultiTunnelDL.Core;

public sealed record GnutellaUploadReceipt(string File, string Sha1, string Kind, long Offset, long RequestedBytes,
    long BytesSent, string Outcome, DateTimeOffset FinishedAt)
{
    public string? Route { get; init; }
    public string? Id { get; init; }
    public string? AdapterId { get; init; }
    public string? PublicationRunId { get; init; }
    public DateTimeOffset? StartedAt { get; init; }
    public int? HttpStatus { get; init; }
    public bool? HeadersSent { get; init; }
    public string? TigerRoot { get; init; }
    public GnutellaThexTreeReceipt? Tree { get; init; }
}

internal static partial class Gnutella
{
    internal static async Task ServeShare(Stream client, OpenGnutellaShare[] shares, DownloadPacer pacer,
        Action<string> started, Action<int> sent, CancellationToken token, Action<GnutellaUploadReceipt>? receipt = null)
    {
        string[] headers;
        using (var requestDeadline = CancellationTokenSource.CreateLinkedTokenSource(token))
        {
            requestDeadline.CancelAfter(TimeSpan.FromSeconds(8));
            headers = await ReadHeaders(client, requestDeadline.Token);
        }
        var request = headers[0].Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (request.Length != 3 || request[2] is not ("HTTP/1.0" or "HTTP/1.1"))
        {
            await ShareResponse(client, "400 Bad Request", 0, "", token);
            return;
        }
        if (request[0] is not ("GET" or "HEAD"))
        {
            await ShareResponse(client, "405 Method Not Allowed", 0, "Allow: GET, HEAD\r\n", token);
            return;
        }
        bool thex = request[1].StartsWith("/uri-res/N2X?", StringComparison.OrdinalIgnoreCase);
        if (SelectShare(request[1], shares) is not { } share)
        {
            await ShareResponse(client, "404 Not Found", 0, "", token);
            return;
        }

        bool head = request[0] == "HEAD";
        string root = share.HashTree.Root;
        string urn = $"X-Gnutella-Content-URN: urn:sha1:{share.File.Sha1}\r\n";
        if (thex)
        {
            byte[] message = share.HashTree.WriteDime();
            await SendContent("thex", 200, "OK", 0, message.Length, $"Content-Type: {GnutellaThex.MediaType}\r\n{urn}",
                (buffer, position) =>
                {
                    message.AsMemory((int)position, buffer.Length).CopyTo(buffer);
                    return ValueTask.FromResult(buffer.Length);
                }, head || receipt is null ? null : share.HashTree.DescribeMessage(message, "local-share", "local-file"));
            return;
        }

        var rangeHeaders = headers.Skip(1).Where(line => line.StartsWith("Range:", StringComparison.OrdinalIgnoreCase)).ToArray();
        string extra = $"Accept-Ranges: bytes\r\nContent-Type: application/octet-stream\r\n{urn}" +
            $"X-Thex-URI: /uri-res/N2X?urn:sha1:{share.File.Sha1};{root}\r\n";
        bool partial = !head && rangeHeaders.Length > 0;
        if ((!head && rangeHeaders.Length > 1) ||
            !ShareRange(partial ? rangeHeaders[0][6..].Trim() : null, share.File.Size, out long offset, out long bytes))
        {
            await SendContent("file-range", 416, "Range Not Satisfiable", 0, 0,
                FormattableString.Invariant($"Content-Range: bytes */{share.File.Size}\r\n"), readBytes: null);
            return;
        }
        if (partial) extra += FormattableString.Invariant($"Content-Range: bytes {offset}-{offset + bytes - 1}/{share.File.Size}\r\n");
        await SendContent(partial ? "file-range" : "file", partial ? 206 : 200, partial ? "Partial Content" : "OK",
            offset, bytes, extra, (buffer, position) => RandomAccess.ReadAsync(share.Stream.SafeFileHandle, buffer, position, token));

        async Task SendContent(string kind, int code, string reason, long start, long requested, string additional,
            Func<Memory<byte>, long, ValueTask<int>>? readBytes, GnutellaThexTreeReceipt? tree = null)
        {
            var startedAt = DateTimeOffset.UtcNow;
            long written = 0;
            bool headersSent = false;
            string outcome = "response-error";
            bool sendsPayload = !head && readBytes is not null;
            if (sendsPayload) started(share.File.Name);
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
            try
            {
                deadline.CancelAfter(TimeSpan.FromSeconds(8));
                await ShareResponse(client, FormattableString.Invariant($"{code} {reason}"), requested, additional, deadline.Token);
                deadline.CancelAfter(Timeout.InfiniteTimeSpan);
                headersSent = true;
                if (code == 416) { outcome = "range-rejected"; return; }
                if (head) return;
                var buffer = new byte[65536];
                outcome = "transfer-error";
                while (written < requested)
                {
                    int length = (int)Math.Min(requested - written, pacer.ReadSize(buffer.Length));
                    int read = await readBytes!(buffer.AsMemory(0, length), start + written);
                    if (read == 0) { outcome = "file-shortened"; throw new EndOfStreamException(I18n.Diagnostic("The Gnutella share file has been shortened.", "acdc62bb644a")); }
                    await pacer.Pace(read, token);
                    deadline.CancelAfter(TimeSpan.FromSeconds(30));
                    await client.WriteAsync(buffer.AsMemory(0, read), deadline.Token);
                    deadline.CancelAfter(Timeout.InfiniteTimeSpan);
                    written += read;
                    sent(read);
                }
                outcome = "sent";
            }
            catch (OperationCanceledException)
            {
                outcome = token.IsCancellationRequested ? "cancelled" : "timed-out";
                throw;
            }
            finally
            {
                if (!head) receipt?.Invoke(new(share.File.Name, share.File.Sha1, kind, start, requested, written, outcome, DateTimeOffset.UtcNow)
                {
                    Id = Guid.NewGuid().ToString("N"), StartedAt = startedAt, HttpStatus = code, HeadersSent = headersSent,
                    TigerRoot = root, Tree = tree
                });
            }
        }
    }

    private static OpenGnutellaShare? SelectShare(string target, OpenGnutellaShare[] shares)
    {
        const string urnPath = "/uri-res/N2R?";
        bool thex = target.StartsWith("/uri-res/N2X?", StringComparison.OrdinalIgnoreCase);
        if (target.StartsWith(urnPath, StringComparison.OrdinalIgnoreCase) || thex)
        {
            var urn = Uri.UnescapeDataString(target[urnPath.Length..]);
            string? hintedRoot = null;
            int semicolon = thex ? urn.IndexOf(';') : -1;
            if (semicolon >= 0)
            {
                hintedRoot = urn[(semicolon + 1)..].Trim();
                if (!ValidTigerRoot(hintedRoot)) return null;
                hintedRoot = hintedRoot.ToUpperInvariant();
                urn = urn[..semicolon].TrimEnd();
            }
            if (TextUrn(urn, out var root) is string sha1 && (hintedRoot is null || root is null || root == hintedRoot))
                return shares.FirstOrDefault(share => share.File.Sha1 == sha1 &&
                    ((root ?? hintedRoot) is not string wanted || wanted == share.HashTree.Root));
            return null;
        }
        if (!target.StartsWith("/get/", StringComparison.Ordinal) || target.IndexOf('/', 5) is < 6) return null;
        int separator = target.IndexOf('/', 5);
        if (!uint.TryParse(target.AsSpan(5, separator - 5), NumberStyles.None, CultureInfo.InvariantCulture, out uint index)) return null;
        string name = Uri.UnescapeDataString(target[(separator + 1)..]);
        return ValidName(name) ? shares.FirstOrDefault(share => share.Index == index && share.File.Name == name) : null;
    }

    internal static bool ShareRange(string? value, long size, out long offset, out long bytes)
    {
        offset = 0;
        bytes = size;
        if (value is null) return true;
        if (size == 0 || !RangeHeaderValue.TryParse(value, out var range) ||
            !range.Unit.Equals("bytes", StringComparison.OrdinalIgnoreCase) || range.Ranges.Count != 1)
            return false;
        var part = range.Ranges.Single();
        if (part.From is not long start)
        {
            if (part.To is not > 0) return false;
            offset = Math.Max(0, size - part.To.Value);
            bytes = size - offset;
            return true;
        }
        if (start >= size || part.To < start) return false;
        offset = start;
        bytes = Math.Min(part.To ?? (size - 1), size - 1) - offset + 1;
        return bytes > 0;
    }

    private static ValueTask ShareResponse(Stream client, string status, long bytes, string extra, CancellationToken token) =>
        client.WriteAsync(Encoding.ASCII.GetBytes(FormattableString.Invariant(
            $"HTTP/1.1 {status}\r\nContent-Length: {bytes}\r\n{extra}Connection: close\r\n\r\n")), token);
}
