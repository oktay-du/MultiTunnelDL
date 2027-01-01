using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using MultiTunnelDL.Core;

internal static class HlsLiveRenditionOfflineChecks
{
    private static readonly Uri Master = new("https://live.fixture.invalid/master.m3u8");
    private const double SegmentSeconds = 1.28;
    private const double SyncTolerance = .025;

    internal static async Task Run(string existingFolder, string ffmpeg, string ffprobe)
    {
        var folder = new DirectoryInfo(Path.GetFullPath(existingFolder));
        ffmpeg = MediaMuxer.LocalExecutable(ffmpeg);
        ffprobe = Path.GetFullPath(ffprobe);
        if (!folder.Exists || folder.Attributes.HasFlag(FileAttributes.ReparsePoint) || ffmpeg.Length == 0 ||
            !string.Equals(Path.GetFileName(ffprobe), "ffprobe.exe", StringComparison.OrdinalIgnoreCase) ||
            !File.Exists(ffprobe) || new DriveInfo(Path.GetPathRoot(ffprobe)!).DriveType != DriveType.Fixed)
            throw new IOException("The live fixture needs an existing local folder, FFmpeg and ffprobe.");

        var originalDirectories = Directory.GetDirectories(folder.FullName);
        var originalScratch = Directory.GetFiles(folder.FullName, "mtdl-media-*");
        var prefix = Path.Combine(folder.FullName, "mtdl-hls-live-" + Guid.NewGuid().ToString("N"));
        string[] mediaFiles = [.. Enumerable.Range(0, 3).Select(index => SegmentFile("video", index)),
            .. Enumerable.Range(0, 4).Select(index => SegmentFile("audio", index))];
        var output = prefix + "-joined.mkv";
        var shortened = prefix + "-shortened.mkv";
        var limited = prefix + "-limited.mkv";
        var rejected = prefix + "-rejected.mkv";
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(35));
        var token = deadline.Token;
        try
        {
            await RunFfmpeg("-f", "lavfi", "-i", "testsrc2=size=128x72:rate=25", "-frames:v", "96", "-an",
                "-c:v", "libx264", "-pix_fmt", "yuv420p", "-preset", "ultrafast", "-g", "32", "-keyint_min", "32",
                "-sc_threshold", "0", "-f", "segment", "-segment_format", "mpegts", "-segment_time", "1.28", prefix + "-video-%02d.ts");
            await RunFfmpeg("-f", "lavfi", "-i", "sine=frequency=523:sample_rate=48000", "-frames:a", "179", "-vn",
                "-c:a", "aac", "-b:a", "96k", "-f", "segment", "-segment_format", "mpegts", "-segment_time", "1.28", prefix + "-audio-%02d.ts");

            var payloads = new Dictionary<string, byte[]>();
            foreach (string track in new[] { "video", "audio" })
                for (int index = 0; index < 3; index++)
                    payloads.Add($"/{track}/{index}.ts", await File.ReadAllBytesAsync(SegmentFile(track, index), token));

            using var previewHandler = new PlaylistFixture(payloads);
            using var previewClient = new HttpClient(previewHandler);
            var preview = await Hls.Inspect(previewClient, Master, 0, ffmpeg, token, audioLanguage: "de", audioName: "Live");
            if (preview is not { Live: true, SeparateAudio: true, AudioName: "Live", AudioLanguage: "de", Revision.Length: 64 } ||
                previewHandler.MediaRequests.Count != 0)
                throw new IOException("Live preview must select the named rendition without requesting segments.");

            using var handler = new PlaylistFixture(payloads);
            using var http = new HttpClient(handler);
            List<long> progress = [];
            HlsTransferAttempt? receipt = null;
            var name = await Hls.Save(http, Master.AbsoluteUri, output, (bytes, _) => progress.Add(bytes), token,
                liveDuration: TimeSpan.FromSeconds(8), ffmpeg: ffmpeg, audioLanguage: "de", audioName: "Live",
                expectedRevision: preview.Revision, observed: result => receipt = result);
            if (name != "video.mkv" || receipt is not { Outcome: "completed", Phase: "mux", Live: true, Tracks.Length: 2 } ||
                receipt.Tracks.Single(track => track.Track == "video") is not
                    { CompletedSegments: 3, LastSequence: 503, RefreshRequests: 2, Boundary: "end-list" } ||
                receipt.Tracks.Single(track => track.Track == "audio") is not
                    { CompletedSegments: 3, LastSequence: 993, RefreshRequests: 3, Boundary: "end-list" } ||
                !progress.SequenceEqual(progress.Order()))
                throw new IOException("The moving live playlists did not complete both aligned tracks.");
            foreach (string track in new[] { "video", "audio" })
                if (!handler.MediaRequests.Where(path => path.StartsWith("/" + track + "/", StringComparison.Ordinal))
                    .SequenceEqual(Enumerable.Range(0, 3).Select(index => $"/{track}/{index}.ts")))
                    throw new IOException("An old, duplicate, or unaligned live segment was accepted.");

            var timing = await ProbeMux(output, 3);
            await RunFfmpeg("-xerror", "-protocol_whitelist", "file", "-format_whitelist", "matroska,webm",
                "-i", output, "-map", "0:v:0", "-map", "0:a:0", "-f", "null", "pipe:1");
            Console.WriteLine(FormattableString.Invariant($"HLS live: 96 video and 180 audio packets over {timing.Duration:F3} s. Peak boundary skew {1000 * timing.Skew:F1} ms."));

            using var shortAudio = new PlaylistFixture(payloads, audioEndsEarly: true);
            using var shortAudioHttp = new HttpClient(shortAudio);
            await Hls.Save(shortAudioHttp, Master.AbsoluteUri, shortened, (_, _) => { }, token,
                liveDuration: TimeSpan.FromSeconds(8), ffmpeg: ffmpeg, observed: result => receipt = result);
            if (receipt is not { Outcome: "completed", Tracks.Length: 2 } ||
                receipt.Tracks.Single(track => track.Track == "video") is not { CompletedSegments: 3, Boundary: "end-list" } ||
                receipt.Tracks.Single(track => track.Track == "audio") is not { CompletedSegments: 2, Boundary: "end-list" })
                throw new IOException("The shorter rendition must finish after two segments while the longer track records three.");
            var shortenedTiming = await ProbeMux(shortened, 2);
            Console.WriteLine(FormattableString.Invariant($"HLS live: when audio ends first, output ends at {shortenedTiming.Duration:F3} s with {1000 * shortenedTiming.Skew:F1} ms skew."));

            using var stalledAudio = new PlaylistFixture(payloads, audioStalls: true);
            using var stalledAudioHttp = new HttpClient(stalledAudio);
            await Hls.Save(stalledAudioHttp, Master.AbsoluteUri, limited, (_, _) => { }, token,
                liveDuration: TimeSpan.FromSeconds(3), ffmpeg: ffmpeg, observed: result => receipt = result);
            if (receipt is not { Outcome: "completed", Phase: "mux", Tracks.Length: 2 } ||
                receipt.Tracks.Single(track => track.Track == "video") is not { CompletedSegments: 2, Boundary: "recording-limit" } ||
                receipt.Tracks.Single(track => track.Track == "audio") is not { CompletedSegments: 1, Boundary: "recording-limit",
                    RolledBackBytes: PartialAudio.PrefixLength } ||
                stalledAudio.MediaRequests.Count(path => path == "/audio/1.ts") != 1)
                throw new IOException("The recording limit must discard a partially transferred audio segment and keep the committed data.");
            var limitedTiming = await ProbeMux(limited, 1);
            Console.WriteLine(FormattableString.Invariant($"HLS live: the recording limit rolls back partial audio and keeps {limitedTiming.Duration:F3} s with {1000 * limitedTiming.Skew:F1} ms skew."));

            using var mismatched = new PlaylistFixture(payloads, neverAlign: true);
            using var mismatchedHttp = new HttpClient(mismatched);
            try
            {
                await Hls.Save(mismatchedHttp, Master.AbsoluteUri, rejected, (_, _) => { }, token,
                    liveDuration: TimeSpan.FromSeconds(4), ffmpeg: ffmpeg);
                throw new InvalidOperationException("Unrelated clocks were accepted as synchronized.");
            }
            catch (IOException error) when (error.Message.Contains("No common segment time", StringComparison.Ordinal) &&
                mismatched.MediaRequests.Count == 0 && !File.Exists(rejected)) { }
            Console.WriteLine("Renditions without a common program time were rejected before requesting media.");
        }
        finally
        {
            foreach (var file in mediaFiles.Append(output).Append(shortened).Append(limited).Append(rejected)) File.Delete(file);
        }
        if (!Directory.GetDirectories(folder.FullName).ToHashSet(StringComparer.OrdinalIgnoreCase).SetEquals(originalDirectories) ||
            !Directory.GetFiles(folder.FullName, "mtdl-media-*").ToHashSet(StringComparer.OrdinalIgnoreCase).SetEquals(originalScratch))
            throw new IOException("The live fixture left a staging file or changed the folder layout.");

        string SegmentFile(string track, int index) => FormattableString.Invariant($"{prefix}-{track}-{index:D2}.ts");

        Task<string> RunFfmpeg(params string[] arguments) =>
            FfmpegMuxOfflineChecks.RunLocal(ffmpeg, folder.FullName, token,
                ["-hide_banner", "-nostdin", "-loglevel", "error", "-n", .. arguments]);

        async Task<(double Duration, double Skew)> ProbeMux(string path, int segments)
        {
            string json = await FfmpegMuxOfflineChecks.RunLocal(ffprobe, folder.FullName, token,
                ["-v", "error", "-protocol_whitelist", "file", "-format_whitelist", "matroska,webm",
                    "-show_packets", "-show_streams", "-show_format",
                    "-show_entries", "packet=stream_index,pts_time,duration_time:stream=index,codec_name,codec_type:format=duration",
                    "-of", "json", path]);
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            var streams = root.GetProperty("streams").EnumerateArray().ToArray();
            if (streams.Length != 2 || streams[0].GetProperty("codec_name").GetString() != "h264" ||
                streams[1].GetProperty("codec_name").GetString() != "aac")
                throw new IOException("The live MKV must contain the selected H.264 pictures and AAC sound.");
            var packets = root.GetProperty("packets").EnumerateArray().GroupBy(packet => packet.GetProperty("stream_index").GetInt32())
                .ToDictionary(track => track.Key, track => track.Select(packet => (Time: Number(packet, "pts_time"),
                    Duration: Number(packet, "duration_time"))).ToArray());
            var video = packets[streams[0].GetProperty("index").GetInt32()];
            var audio = packets[streams[1].GetProperty("index").GetInt32()];
            if (video.Length != 32 * segments || audio.Length != 60 * segments ||
                video.Zip(video.Skip(1)).Any(pair => Math.Abs(pair.Second.Time - pair.First.Time - .04) > .0011) ||
                audio.Zip(audio.Skip(1)).Any(pair => Math.Abs(pair.Second.Time - pair.First.Time - 1024d / 48000) > .0011))
                throw new IOException($"The live MKV skipped, repeated or mistimed packets (video {video.Length}, audio {audio.Length}).");
            var boundarySkew = Enumerable.Range(0, segments).Max(index => Math.Abs(video[32 * index].Time - audio[60 * index].Time));
            double endSkew = Math.Abs((video[^1].Time + video[^1].Duration) - (audio[^1].Time + audio[^1].Duration));
            double duration = Number(root.GetProperty("format"), "duration");
            if (boundarySkew > SyncTolerance || endSkew > SyncTolerance || Math.Abs(duration - segments * SegmentSeconds) > SyncTolerance)
                throw new IOException($"Live tracks lost synchronization ({boundarySkew:F3} s at a segment boundary, {endSkew:F3} s at the end).");
            return (duration, Math.Max(boundarySkew, endSkew));

            static double Number(JsonElement item, string key) =>
                double.Parse(item.GetProperty(key).GetString()!, CultureInfo.InvariantCulture);
        }
    }

    private sealed class PlaylistFixture(Dictionary<string, byte[]> payloads, bool neverAlign = false, bool audioEndsEarly = false,
        bool audioStalls = false)
        : HttpMessageHandler
    {
        internal ConcurrentQueue<string> MediaRequests { get; } = new();
        private int videoPlaylists, audioPlaylists;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (request.Method != HttpMethod.Get || request.RequestUri is not { Scheme: "https", Host: "live.fixture.invalid", Query: "" } uri)
                throw new InvalidOperationException("The live fixture can only serve its memory-backed URLs.");
            if (uri.AbsolutePath == "/master.m3u8") return Response("""
                #EXTM3U
                #EXT-X-MEDIA:TYPE=AUDIO,GROUP-ID="live",NAME="Live",LANGUAGE="de",DEFAULT=YES,AUTOSELECT=YES,URI="audio.m3u8"
                #EXT-X-STREAM-INF:BANDWIDTH=150000,RESOLUTION=128x72,AUDIO="live"
                video.m3u8
                """);
            if (audioStalls && uri.AbsolutePath == "/video.m3u8")
                return Response(Playlist(501, "2026-12-15T00:00:01.280Z", false, "/video/0.ts", "/video/1.ts"));
            if (audioStalls && uri.AbsolutePath == "/audio.m3u8")
                return Response(Playlist(991, "2026-12-15T01:00:01.280+01:00", false, "/audio/0.ts", "/audio/1.ts"));
            if (uri.AbsolutePath == "/video.m3u8")
                return Response(Interlocked.Increment(ref videoPlaylists) switch
                {
                    1 or 2 => Playlist(500, "2026-12-15T00:00:00.000Z", false, "/video/pre-roll.ts", "/video/0.ts"),
                    3 => Playlist(501, "2026-12-15T00:00:01.280Z", false, "/video/0.ts", "/video/1.ts"),
                    _ => Playlist(502, "2026-12-15T00:00:02.560Z", true, "/video/1.ts", "/video/2.ts")
                });
            if (uri.AbsolutePath == "/audio.m3u8")
                return Response(neverAlign
                    ? Playlist(900, "2026-12-15T01:01:00.000+01:00", true, "/audio/too-late.ts")
                    : Interlocked.Increment(ref audioPlaylists) switch
                    {
                        1 => Playlist(990, "2026-12-15T00:59:58.720+01:00", false, "/audio/pre-roll.ts"),
                        2 or 3 => Playlist(991, "2026-12-15T01:00:01.280+01:00", false, "/audio/0.ts"),
                        4 => Playlist(991, "2026-12-15T01:00:01.280+01:00", audioEndsEarly, "/audio/0.ts", "/audio/1.ts"),
                        _ => Playlist(992, "2026-12-15T01:00:02.560+01:00", true, "/audio/1.ts", "/audio/2.ts")
                    });
            MediaRequests.Enqueue(uri.AbsolutePath);
            if (audioStalls && uri.AbsolutePath == "/audio/1.ts")
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    RequestMessage = request,
                    Content = new StreamContent(new PartialAudio(payloads[uri.AbsolutePath]))
                });
            return payloads.TryGetValue(uri.AbsolutePath, out var bytes)
                ? Reply(bytes)
                : throw new InvalidOperationException("Unplanned or misaligned segment requested: " + uri.AbsolutePath);

            Task<HttpResponseMessage> Response(string body) => Reply(Encoding.UTF8.GetBytes(body));

            Task<HttpResponseMessage> Reply(byte[] data) => Task.FromResult(
                new HttpResponseMessage(HttpStatusCode.OK) { RequestMessage = request, Content = new ByteArrayContent(data) });
        }

        private static string Playlist(int sequence, string start, bool finished, params string[] segments) =>
            FormattableString.Invariant($"#EXTM3U\n#EXT-X-TARGETDURATION:2\n#EXT-X-MEDIA-SEQUENCE:{sequence}\n#EXT-X-PROGRAM-DATE-TIME:{start}\n") +
            string.Concat(segments.Select(segment => "#EXTINF:1.28,\n" + segment + "\n")) + (finished ? "#EXT-X-ENDLIST\n" : "");
    }

    private sealed class PartialAudio(byte[] bytes) : MemoryStream(bytes[..PrefixLength], writable: false)
    {
        internal const int PrefixLength = 188 * 3;
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (Position < Length) return await base.ReadAsync(buffer, cancellationToken);
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            return 0;
        }
    }
}
