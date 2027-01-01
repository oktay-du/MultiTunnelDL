using System.Net;
using System.Net.Http.Headers;
using MultiTunnelDL.Core;

internal static class RangeIntegrityChecks
{
    private const int Length = 4 * 1024 * 1024 + 17;
    private static readonly Uri Source = new("https://fixture.invalid/data");
    private static readonly EntityTagHeaderValue Version = new("\"stable\"");

    private sealed class Fixture(byte[] data, string mode) : HttpMessageHandler
    {
        public int Requests;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Interlocked.Increment(ref Requests);
            var range = request.Headers.Range!.Ranges.Single();
            int first = checked((int)range.From!.Value);
            int last = checked((int)range.To!.Value);
            if (request.RequestUri != Source || request.Headers.IfRange?.EntityTag != Version &&
                request.Headers.IfRange?.EntityTag?.Tag != Version.Tag)
                throw new InvalidOperationException("Invalid range request");
            int count = last - first + 1;
            int actual = mode == "truncated" && last == Length - 1 ? count - Length / 100 : count;
            var response = new HttpResponseMessage(mode switch
            {
                "ignored" => HttpStatusCode.OK,
                "unsatisfied" => HttpStatusCode.RequestedRangeNotSatisfiable,
                _ => HttpStatusCode.PartialContent
            }) { Content = new ByteArrayContent(data, first, actual) };
            response.Headers.ETag = mode == "changed" ? new("\"other\"") : Version;
            response.Content.Headers.ContentRange = new ContentRangeHeaderValue(first, last, Length);
            response.Content.Headers.ContentLength = count + (mode == "wrong-length" ? 1 : 0);
            return Task.FromResult(response);
        }
    }

    private sealed class FullVolume(string path) : FileStream(path, FileMode.CreateNew, FileAccess.Write,
        FileShare.None, 1, FileOptions.Asynchronous | FileOptions.RandomAccess)
    {
        public override void Flush(bool flushToDisk)
        {
            if (flushToDisk) throw new IOException("Synthetic disk full", unchecked((int)0x80070070));
            base.Flush(false);
        }
    }

    internal static async Task Run(string folder)
    {
        var data = new byte[Length];
        new Random(441).NextBytes(data);
        string target = Path.Combine(folder, "Resume test ü.tmp");
        using (var client = new HttpClient(new Fixture(data, "valid")))
        using (var pacer = new DownloadPacer())
        {
            using (var held = RangeBudget.TryEnter(client, 7))
            {
                if (held is null || RangeBudget.TryEnter(client, 2) != null ||
                    await HttpRanges.TrySave(client, Source, target, Length, Version, 2, "", pacer, _ => {}, default) ||
                    File.Exists(target)) throw new InvalidOperationException("Range admission failed");
            }
            bool reportedComplete = false;
            try
            {
                await HttpRanges.TrySave(client, Source, target, Length, Version, 2, "", pacer,
                    n => reportedComplete |= n == Length, default, openOutput: p => new FullVolume(p));
                throw new InvalidOperationException("Disk-full error ignored");
            }
            catch (IOException e) when (e.HResult == unchecked((int)0x80070070)) { }
            if (reportedComplete || File.Exists(target)) throw new InvalidOperationException("Published failed output");
            using var restored = RangeBudget.TryEnter(client, 8) ?? throw new InvalidOperationException("Leaked slots");
        }
        using (var transport = Transport.OpenLocalHttp())
        using (var other = Transport.OpenLocalHttp())
        using (var request = new HttpRequestMessage(HttpMethod.Get, Source))
        {
            request.Headers.Add("Cookie", "fixture=A");
            using var a = transport.DownloadClient(request, null, null);
            using var same = transport.DownloadClient(request, null, null);
            using var separate = other.DownloadClient(request, null, null);
            request.Headers.Remove("Cookie");
            request.Headers.Add("Cookie", "fixture=B");
            using var b = transport.DownloadClient(request, null, null);
            if (a.Client != same.Client || a.Client == b.Client || a.Client == separate.Client ||
                a.Client == transport.Client) throw new InvalidOperationException("Wrong session pool");
        }
        async Task<bool> Save(string mode)
        {
            using var pacer = new DownloadPacer();
            using var handler = new Fixture(data, mode);
            using var client = new HttpClient(handler);
            var ok = await HttpRanges.TrySave(client, Source, target, Length, Version, 2, "", pacer, _ => {}, default);
            if (ok && handler.Requests != 2) throw new InvalidOperationException("Unexpected segment count");
            return ok;
        }
        foreach (var mode in new[] {"ignored", "unsatisfied", "changed", "wrong-length", "truncated"})
        {
            bool saved;
            try { saved = await Save(mode); }
            catch (IOException) when (mode == "truncated") { saved = false; }
            if (saved || File.Exists(target)) throw new InvalidOperationException("False completion " + mode);
        }
        if (!await Save("ok") || !File.ReadAllBytes(target).SequenceEqual(data))
            throw new InvalidOperationException("Restart did not preserve byte positions");
        File.Delete(target);
        async Task<bool> Race()
        {
            try { return await Save("ok"); }
            catch (IOException) { return false; }
        }
        var jobs = await Task.WhenAll(Race(), Race());
        if (jobs.Count(ok => ok) != 1 || !File.ReadAllBytes(target).SequenceEqual(data))
            throw new InvalidOperationException("Competing writers changed the completed file");
        File.Delete(target);
        foreach (var (legacy, expected) in new[] { ("cff72948cf4c","Waiting"), ("9dd9e4204ba3","Downloading"),
            ("25d52d7e8665","Finished"), ("02a733f1648a","Paused"), ("f6cc01cb7edb","Error"),
            ("a55bfc47cdfe","Conflict"), ("538eb08f1367","Skipped") })
        {
            var old = new DownloadItem("fixture",Source.AbsoluteUri,"fixture.invalid")
                { Status = UiText.LegacyLabel(legacy), Bytes = Length - 1, File = target };
            var value = System.Text.Json.JsonSerializer.Serialize(old,Storage.Json);
            var restored = System.Text.Json.JsonSerializer.Deserialize<DownloadItem>(value, Storage.Json)!;
            if (restored.Status != expected || restored.Bytes != Length - 1 || restored.File != target)
                throw new InvalidOperationException("Lost resume metadata");
        }
    }
}
