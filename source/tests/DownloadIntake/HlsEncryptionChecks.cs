using System.Buffers.Binary;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using MultiTunnelDL.Core;

internal static class HlsEncryptionChecks
{
    internal static async Task Run(string directory)
    {
        var firstKey = Enumerable.Range(1, 16).Select(value => (byte)value).ToArray();
        var secondKey = Enumerable.Range(17, 16).Select(value => (byte)value).ToArray();
        using var handler = new Fixture(new Dictionary<string, byte[]>
        {
            ["/a.key"] = firstKey, ["/b.key"] = secondKey,
            ["/one.ts"] = Encrypt(firstKey, 308, "first segment"u8),
            ["/two.ts"] = Encrypt(firstKey, 309, "second segment"u8),
            ["/three.ts"] = Encrypt(secondKey, 42, "rotated key"u8),
            ["/four.ts"] = "plain"u8.ToArray(),
            ["/init.mp4"] = Encrypt(secondKey, 42, "init"u8),
            ["/clip.mp4"] = Encrypt(secondKey, 42, "clip"u8),
            ["/ranges.mp4"] = [.. Encrypt(secondKey, 42, "init"u8), .. Encrypt(secondKey, 42, "clip"u8),
                .. Encrypt(secondKey, 42, "next"u8)],
            ["/ranges.m3u8"] = """
                #EXTM3U
                #EXT-X-KEY:METHOD=AES-128,URI="b.key",IV=0x2a
                #EXT-X-MAP:URI="ranges.mp4",BYTERANGE="16@0"
                #EXT-X-BYTERANGE:16@16
                ranges.mp4
                #EXT-X-BYTERANGE:16
                ranges.mp4
                #EXT-X-ENDLIST
                """u8.ToArray(),
            ["/bad-ranges.m3u8"] = """
                #EXTM3U
                #EXT-X-BYTERANGE:4@0
                four.ts
                #EXT-X-ENDLIST
                """u8.ToArray(),
            ["/vod.m3u8"] = """
                #EXTM3U
                #EXT-X-MEDIA-SEQUENCE:308
                #EXT-X-KEY:METHOD=AES-128,URI="a.key",KEYFORMAT="identity"
                one.ts
                two.ts
                #EXT-X-KEY:METHOD=AES-128,URI="b.key",IV=0x2a
                three.ts
                #EXT-X-KEY:METHOD=NONE
                four.ts
                #EXT-X-ENDLIST
                """u8.ToArray(),
            ["/with-init.m3u8"] = """
                #EXTM3U
                #EXT-X-KEY:METHOD=AES-128,URI="b.key",IV=0x2a
                #EXT-X-MAP:URI="init.mp4"
                clip.mp4
                #EXT-X-ENDLIST
                """u8.ToArray(),
            ["/cooldown.m3u8"] = "#EXTM3U\nslow.ts\nfour.ts\n#EXT-X-ENDLIST\n"u8.ToArray(),
            ["/unsupported.m3u8"] = """
                #EXTM3U
                #EXT-X-KEY:METHOD=SAMPLE-AES,URI="a.key"
                one.ts
                #EXT-X-ENDLIST
                """u8.ToArray()
        });
        using var client = new HttpClient(handler);
        var target = Path.Combine(directory, "hls-encryption-vod");
        long progressed = 0;
        var name = await Hls.Save(client, "https://hls.example.invalid/vod.m3u8", target, (count, _) => progressed = count,
            default, segmentRetries: 1);
        var expected = "first segmentsecond segmentrotated keyplain"u8.ToArray();
        if (name != "vod.ts" || progressed != expected.Length || !File.ReadAllBytes(target).SequenceEqual(expected) ||
            handler.Requests.Count(path => path == "/a.key") != 1 || handler.Requests.Count(path => path == "/b.key") != 1 ||
            handler.Requests.Count(path => path == "/two.ts") != 2)
            throw new IOException("HLS AES-128 key changes and media sequence IVs did not round-trip.");
        var mapTarget = Path.Combine(directory, "hls-encryption-map");
        name = await Hls.Save(client, "https://hls.example.invalid/with-init.m3u8", mapTarget, (_, _) => { }, default);
        if (name != "with-init.mp4" || !File.ReadAllBytes(mapTarget).AsSpan().SequenceEqual("initclip"u8))
            throw new IOException("Encrypted HLS initialization or segment order failed.");
        var rangeTarget = Path.Combine(directory, "hls-encryption-ranges");
        name = await Hls.Save(client, "https://hls.example.invalid/ranges.m3u8", rangeTarget, (_, _) => { }, default);
        if (name != "ranges.mp4" || !File.ReadAllBytes(rangeTarget).AsSpan().SequenceEqual("initclipnext"u8) ||
            !handler.Ranges.SequenceEqual([(0L, 15L), (16L, 31L), (32L, 47L)]))
            throw new IOException("HLS fragmented byte ranges, implicit offsets and encrypted ranges failed.");
        var invalidRange = Path.Combine(directory, "hls-unconfirmed-range");
        try
        {
            await Hls.Save(client, "https://hls.example.invalid/bad-ranges.m3u8", invalidRange, (_, _) => { }, default);
            throw new InvalidOperationException("An ignored HLS Range request was accepted.");
        }
        catch (IOException) when (new FileInfo(invalidRange).Length == 0) { }
        var waiting = Path.Combine(directory, "hls-provider-cooldown");
        try
        {
            await Hls.Save(client, "https://hls.example.invalid/cooldown.m3u8", waiting, (_, _) => { }, default,
                segmentRetries: 3, connections: 2);
            throw new InvalidOperationException("The HLS provider waiting time was ignored.");
        }
        catch (ProviderFailureException error) when (error.Failure is { HttpStatus: 429, RetryAt: { } retry } && retry > DateTimeOffset.UtcNow) { }
        if (handler.Requests.Count(path => path == "/slow.ts") != 1)
            throw new IOException("An HLS cooldown must stop immediate parallel retries.");
        var rejected = Path.Combine(directory, "hls-unsupported");
        try
        {
            await Hls.Save(client, "https://hls.example.invalid/unsupported.m3u8", rejected, (_, _) => { }, default);
            throw new InvalidOperationException("Unsupported HLS encryption was accepted.");
        }
        catch (IOException) when (!File.Exists(rejected)) { }
        Console.WriteLine("HLS AES-128 key rotation, implicit and explicit IVs, encrypted initialization and unsupported encryption verified.");
    }

    private static byte[] Encrypt(byte[] key, ulong sequence, ReadOnlySpan<byte> payload)
    {
        using var aes = Aes.Create();
        aes.Key = key;
        Span<byte> iv = stackalloc byte[16];
        iv.Clear();
        BinaryPrimitives.WriteUInt64BigEndian(iv[8..], sequence);
        return aes.EncryptCbc(payload, iv, PaddingMode.PKCS7);
    }

    private sealed class Fixture(Dictionary<string, byte[]> responses) : HttpMessageHandler
    {
        internal List<string> Requests { get; } = [];
        internal List<(long First, long Last)> Ranges { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.AbsolutePath;
            Requests.Add(path);
            if (path == "/slow.ts")
            {
                var wait = new HttpResponseMessage(HttpStatusCode.TooManyRequests) { RequestMessage = request };
                wait.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromMinutes(1));
                return Task.FromResult(wait);
            }
            if (path == "/two.ts" && Requests.Count(item => item == path) == 1)
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable) { RequestMessage = request });
            if (path == "/ranges.mp4" && request.Headers.Range?.Ranges.Single() is { From: long first, To: long last })
            {
                Ranges.Add((first, last));
                var bytes = responses[path];
                var partial = new HttpResponseMessage(HttpStatusCode.PartialContent)
                {
                    RequestMessage = request,
                    Content = new ByteArrayContent(bytes, (int)first, (int)(last - first + 1))
                };
                partial.Content.Headers.ContentRange = new ContentRangeHeaderValue(first, last, bytes.Length);
                return Task.FromResult(partial);
            }
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(responses[path]),
                RequestMessage = request
            });
        }
    }
}
