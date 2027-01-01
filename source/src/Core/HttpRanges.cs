using System.Buffers;
using System.Net;
using System.Net.Http.Headers;

namespace MultiTunnelDL.Core;

internal static class HttpRanges
{
    private const int MinimumSegment = 2 * 1024 * 1024;

    internal static async Task<bool> TrySave(HttpClient http, Uri address, string staging, long length,
        EntityTagHeaderValue tag, int maximumConnections, string userAgent, DownloadPacer pacer, Action<long> progress,
        CancellationToken token, DownloadHttpHeaders? headers = null, HttpDownloadSession? session = null,
        bool publicOnly = false, Func<string, FileStream>? openOutput = null)
    {
        var connections = (int)Math.Min(Math.Min(maximumConnections, 8), length / MinimumSegment);
        if (connections < 2 || tag.IsWeak) return false;
        // Never wait for extra slots with an open fallback response.
        using var slots = RangeBudget.TryEnter(http, connections);
        if (slots is null) return false;
        using var workers = CancellationTokenSource.CreateLinkedTokenSource(token);
        long written = 0;
        bool completed = false;
        bool created = false;
        var rejected = 0;
        try
        {
            await using var output = openOutput?.Invoke(staging) ?? new FileStream(staging, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                bufferSize: 1, FileOptions.Asynchronous | FileOptions.RandomAccess);
            created = true;
            output.SetLength(length);
            var handle = output.SafeFileHandle;
            var tasks = Enumerable.Range(0, connections).Select(SaveRange).ToArray();
            await Task.WhenAll(tasks);
            if (Volatile.Read(ref rejected) == 0 && written == length)
            {
                await output.FlushAsync(token);
                output.Flush(flushToDisk: true);
                progress(length);
                completed = true;
            }
            return completed;

            async Task SaveRange(int index)
            {
                var size = length / connections;
                long first = index * size;
                long last = index == connections - 1 ? length - 1 : first + size - 1;
                using var time = CancellationTokenSource.CreateLinkedTokenSource(workers.Token);
                try
                {
                    using var request = new HttpRequestMessage(HttpMethod.Get, address);
                    request.Headers.Range = new RangeHeaderValue(first, last);
                    request.Headers.IfRange = new RangeConditionHeaderValue(tag);
                    request.Headers.AcceptEncoding.ParseAdd("identity");
                    if (userAgent.Length > 0) request.Headers.UserAgent.ParseAdd(userAgent);
                    headers?.Apply(request);
                    session?.Apply(request);
                    request.Options.Set(Transport.NoRedirect, true);
                    if(publicOnly)request.Options.Set(Transport.BuiltinDownload,true);
                    time.CancelAfter(TimeSpan.FromSeconds(45));
                    using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, time.Token);
                    var range = response.Content.Headers.ContentRange;
                    if (response.StatusCode != HttpStatusCode.PartialContent || response.Headers.ETag?.ToString() != tag.ToString() ||
                        range?.Unit != "bytes" || range.From != first || range.To != last || range.Length != length ||
                        response.Content.Headers.ContentEncoding.Count != 0 ||
                        response.Content.Headers.ContentLength is long declared && declared != last - first + 1)
                    {
                        Interlocked.Exchange(ref rejected, 1);
                        await workers.CancelAsync();
                        return;
                    }
                    await using var input = await response.Content.ReadAsStreamAsync(time.Token);
                    var buffer = ArrayPool<byte>.Shared.Rent(65536);
                    try
                    {
                        long offset = first;
                        while (offset <= last)
                        {
                            time.CancelAfter(TimeSpan.FromSeconds(45));
                            var count = Math.Min(pacer.ReadSize(65536), (int)Math.Min(65536, last - offset + 1));
                            var read = await input.ReadAsync(buffer.AsMemory(0, count), time.Token);
                            time.CancelAfter(Timeout.InfiniteTimeSpan);
                            if (read == 0) throw new IOException(I18n.Diagnostic("An HTTP segment ended prematurely.", "b84d8fba8b61"));
                            await pacer.Pace(read, workers.Token);
                            await RandomAccess.WriteAsync(handle, buffer.AsMemory(0, read), offset, workers.Token);
                            offset += read;
                            var after = Interlocked.Add(ref written, read);
                            if ((after >> 19) != ((after - read) >> 19) && after < length) progress(after);
                        }
                        time.CancelAfter(TimeSpan.FromSeconds(45));
                        if (await input.ReadAsync(buffer.AsMemory(0, 1), time.Token) != 0)
                            throw new IOException(I18n.Diagnostic("An HTTP segment crossed the confirmed byte range.", "fde38af477ff"));
                    }
                    finally { ArrayPool<byte>.Shared.Return(buffer, clearArray: true); }
                }
                catch (OperationCanceledException) when (Volatile.Read(ref rejected) != 0 && !token.IsCancellationRequested) { }
                catch
                {
                    await workers.CancelAsync();
                    throw;
                }
            }
        }
        finally
        {
            if (created && !completed) File.Delete(staging);
        }
    }
}
