using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using MultiTunnelDL.Core;

internal static class HlsMuxChecks
{
    internal static async Task Run(string directory, string ffmpeg)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(25));
        var token = deadline.Token;
        var video = Path.Combine(directory, "source-video.ts");
        var audio = Path.Combine(directory, "source-audio.ts");
        await Ffmpeg("-f", "lavfi", "-i", "testsrc2=size=64x64:rate=25", "-t", "1", "-c:v", "mpeg2video", "-f", "mpegts", video);
        await Ffmpeg("-f", "lavfi", "-i", "sine=frequency=440:sample_rate=48000", "-t", "1", "-c:a", "aac", "-f", "mpegts", audio);
        using var fixture = new PlaylistFixture(await File.ReadAllBytesAsync(video, token), await File.ReadAllBytesAsync(audio, token));
        using var client = new HttpClient(fixture);
        var manifest = new Uri("https://example.invalid/master.m3u8");
        using var previewFixture = new PlaylistFixture([], []);
        using var previewClient = new HttpClient(previewFixture);
        var preview = await Hls.Inspect(previewClient, manifest, 32, ffmpeg, token);
        if (preview is not { OutputName: "video.mkv", Live: false, Height: 64, Bandwidth: 300000,
                AudioLanguage: "en-US", SeparateAudio: true, MediaSegments: 1, AudioSegments: 1, AboveHeightLimit: true } ||
            preview.Duration != TimeSpan.FromSeconds(1) ||
            !previewFixture.Paths.SequenceEqual(["/master.m3u8", "/video.m3u8", "/main.m3u8"]))
            throw new InvalidOperationException("The HLS preview must describe the selected rendition while requesting only playlists.");
        using var choiceFixture = new PlaylistFixture([], []);
        using var choiceClient = new HttpClient(choiceFixture);
        var alternate = await Hls.Inspect(choiceClient, manifest, 32, ffmpeg, token, audioLanguage: "de");
        if (alternate is not { AudioLanguage: "de-CH", RequestedAudioLanguage: "de", SeparateAudio: true } ||
            alternate.AudioOptions.Length != 3 || alternate.Revision is null || alternate.Revision == preview.Revision ||
            !choiceFixture.Paths.SequenceEqual(["/master.m3u8", "/video.m3u8", "/other.m3u8"]))
            throw new InvalidOperationException("Selecting another HLS language did not choose the expected rendition.");
        try
        {
            await Hls.Inspect(choiceClient, manifest, 32, ffmpeg, token, audioLanguage: "fr");
            throw new InvalidOperationException("An unavailable HLS language silently chose a different rendition.");
        }
        catch (FormatException) { }
        using var namedFixture = new PlaylistFixture([], []);
        using var namedClient = new HttpClient(namedFixture);
        var named = await Hls.Inspect(namedClient, manifest, 32, ffmpeg, token, audioLanguage: "de", audioName: "Commentary");
        if (named is not { AudioName: "Commentary", RequestedAudioName: "Commentary", AudioLanguage: "de-CH" } ||
            named.Revision == alternate.Revision || !namedFixture.Paths.SequenceEqual(["/master.m3u8", "/video.m3u8", "/commentary.m3u8"]))
            throw new InvalidOperationException("A named track must select its playlist even when another track has the same language.");
        var stalePath = Path.Combine(directory, "changed-hls-selection.tmp");
        try
        {
            await Hls.Save(choiceClient, manifest.AbsoluteUri, stalePath, (_, _) => { }, token, maximumHeight: 32, ffmpeg: ffmpeg,
                audioLanguage: "de", expectedRevision: preview.Revision);
            throw new InvalidOperationException("A changed HLS audio rendition accepted an earlier revision.");
        }
        catch (HlsPreviewChangedException) when (!File.Exists(stalePath) && !choiceFixture.Paths.Any(path => path.EndsWith(".ts"))) { }
        var destination = Path.Combine(directory, "muxed.tmp");
        HlsMediaInfo? savedMedia = null;
        var name = await Hls.Save(client, manifest.AbsoluteUri, destination, (_, _) => { }, token,
            maximumHeight: 32, ffmpeg: ffmpeg, completed: info => savedMedia = info, expectedRevision: preview.Revision);
        if (savedMedia is null || !savedMedia.AudioOptions.SequenceEqual(preview.AudioOptions) ||
            (savedMedia with { AudioOptions = [] }) != (preview with { AudioOptions = [] }))
            throw new InvalidOperationException("HLS preview and completed download selected different renditions.");
        if (name != "video.mkv" || !fixture.Paths.SequenceEqual(["/master.m3u8", "/video.m3u8", "/main.m3u8", "/video.ts", "/main.ts"]) ||
            Directory.EnumerateDirectories(directory, ".media-*").Any())
            throw new Exception("The default HLS audio rendition was not muxed or its temporary files were left behind.");
        await Ffmpeg("-protocol_whitelist", "file", "-f", "matroska", "-i", destination, "-map", "0:v:0", "-map", "0:a:0", "-f", "null", "-");
        using var liveFixture = new PlaylistFixture(await File.ReadAllBytesAsync(video, token),
            await File.ReadAllBytesAsync(audio, token), live: true);
        using var liveClient = new HttpClient(liveFixture);
        var livePath = Path.Combine(directory, "live-muxed.tmp");
        List<long> progress = [];
        var liveName = await Hls.Save(liveClient, "https://example.invalid/master.m3u8", livePath,
            (bytes, _) => progress.Add(bytes), token, liveDuration: TimeSpan.FromSeconds(4), ffmpeg: ffmpeg);
        if (liveName != "video.mkv" || liveFixture.Paths.Contains("/before-audio.ts") ||
            !liveFixture.Paths.Contains("/video.ts") || !liveFixture.Paths.Contains("/main.ts") ||
            !progress.SequenceEqual(progress.Order()) || Directory.EnumerateDirectories(directory, ".media-*").Any())
            throw new Exception("Live video and audio were not aligned by program time or progress regressed.");
        await Ffmpeg("-protocol_whitelist", "file", "-f", "matroska", "-i", livePath, "-map", "0:v:0", "-map", "0:a:0", "-f", "null", "-");
        const string youtubeSource = "https://www.youtube.com/watch?v=abcdefghijk";
        byte[] youtubeReply = """
            {"id":"abcdefghijk","title":"YouTube fixture","http_headers":{"User-Agent":"Fixture Browser"},
             "requested_formats":[
               {"protocol":"https","acodec":"aac","vcodec":"none","ext":"m4a","url":"https://a.example.googlevideo.com/audio"},
               {"protocol":"https","acodec":"none","vcodec":"avc1","ext":"mp4","url":"https://v.example.googlevideo.com/video"}
             ]}
            """u8.ToArray();
        var youtube = YouTubeMedia.Parse(youtubeReply, youtubeSource, ffmpeg);
        using var media = new HttpClient(new YouTubeFixture(await File.ReadAllBytesAsync(video, token), await File.ReadAllBytesAsync(audio, token)));
        using var pacer = new DownloadPacer();
        var youtubePath = Path.Combine(directory, "youtube-muxed.tmp");
        var youtubeName = await youtube.SaveSeparate(media, youtubePath, _ => { }, pacer, token);
        if (youtubeName != "YouTube fixture.mkv" || Directory.EnumerateDirectories(directory, ".media-*").Any())
            throw new Exception("YouTube track selection or local MKV export failed.");
        await Ffmpeg("-protocol_whitelist", "file", "-f", "matroska", "-i", youtubePath, "-map", "0:v:0", "-map", "0:a:0", "-f", "null", "-");
        try
        {
            YouTubeMedia.Parse(youtubeReply, youtubeSource);
            throw new Exception("YouTube separate-track mode was used without a configured muxer.");
        }
        catch (FormatException) { }
        Console.WriteLine("Separate VOD and synchronized live HLS renditions, plus YouTube tracks, muxed offline into readable MKV files.");

        async Task Ffmpeg(params string[] arguments)
        {
            var info = new ProcessStartInfo(ffmpeg)
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true
            };
            foreach (var arg in new[] { "-hide_banner", "-nostdin", "-loglevel", "error" }.Concat(arguments))
                info.ArgumentList.Add(arg);
            using var process = Process.Start(info) ?? throw new IOException("The local FFmpeg executable could not start.");
            Task<string> stderr = process.StandardError.ReadToEndAsync(token);
            try
            {
                await process.WaitForExitAsync(token);
                if (process.ExitCode != 0) throw new IOException(await stderr);
            }
            finally { if (!process.HasExited) process.Kill(); }
        }
    }

    private sealed class YouTubeFixture(byte[] video, byte[] audio) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            if (!request.Options.TryGetValue(Transport.NoRedirect, out bool manual) || !manual ||
                request.Headers.UserAgent.ToString() != "Fixture Browser" || request.Headers.Contains("Cookie"))
                throw new Exception("A YouTube media request lost the firm routing and header restrictions.");
            byte[] payload = request.RequestUri?.AbsolutePath switch
            {
                "/video" => video,
                "/audio" => audio,
                _ => throw new Exception("Unexpected URL in the offline YouTube mux fixture.")
            };
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { RequestMessage = request, Content = new ByteArrayContent(payload) });
        }
    }

    private sealed class PlaylistFixture(byte[] video, byte[] audio, bool live = false) : HttpMessageHandler
    {
        internal ConcurrentQueue<string> Paths { get; } = new();
        private int videos, sounds;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            var path = request.RequestUri!.AbsolutePath;
            Paths.Enqueue(path);
            byte[] content = path switch
            {
                "/master.m3u8" => """
                    #EXTM3U
                    #EXT-X-MEDIA:TYPE=AUDIO,GROUP-ID="a",NAME="Alternate",LANGUAGE="de-CH",URI="other.m3u8",AUTOSELECT=YES
                    #EXT-X-MEDIA:TYPE=AUDIO,GROUP-ID="a",NAME="Main",LANGUAGE="en-US",URI="main.m3u8",DEFAULT=YES,AUTOSELECT=YES
                    #EXT-X-MEDIA:TYPE=AUDIO,GROUP-ID="a",NAME="Commentary",LANGUAGE="de-CH",URI="commentary.m3u8"
                    #EXT-X-STREAM-INF:BANDWIDTH=300000,RESOLUTION=64x64,AUDIO="a"
                    video.m3u8
                    """u8.ToArray(),
                "/video.m3u8" when live => LivePlaylist(
                    "#EXT-X-MEDIA-SEQUENCE:500\n#EXT-X-PROGRAM-DATE-TIME:2025-01-01T00:00:00Z\n#EXTINF:1.0,\nbefore-audio.ts\n#EXTINF:1.0,\nvideo.ts\n",
                    Interlocked.Increment(ref videos)),
                "/main.m3u8" when live => LivePlaylist(
                    "#EXT-X-MEDIA-SEQUENCE:991\n#EXT-X-PROGRAM-DATE-TIME:2025-01-01T01:00:01+01:00\n#EXTINF:1.0,\nmain.ts\n",
                    Interlocked.Increment(ref sounds)),
                "/video.m3u8" => "#EXTM3U\n#EXTINF:1.0,\nvideo.ts\n#EXT-X-ENDLIST\n"u8.ToArray(),
                "/main.m3u8" => "#EXTM3U\n#EXTINF:1.0,\nmain.ts\n#EXT-X-ENDLIST\n"u8.ToArray(),
                "/other.m3u8" or "/commentary.m3u8" => "#EXTM3U\n#EXTINF:1.0,\nmain.ts\n#EXT-X-ENDLIST\n"u8.ToArray(),
                "/video.ts" => video,
                "/main.ts" => audio,
                _ => throw new IOException("Unexpected URI in the offline HLS mux fixture.")
            };
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { RequestMessage = request, Content = new ByteArrayContent(content) });
        }

        private static byte[] LivePlaylist(string segments, int requests) =>
            System.Text.Encoding.UTF8.GetBytes("#EXTM3U\n#EXT-X-TARGETDURATION:1\n" + segments +
                (requests > 1 ? "#EXT-X-ENDLIST\n" : ""));
    }
}
