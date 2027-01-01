using System.Buffers.Binary;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using MultiTunnelDL.Core;

internal static class FfmpegMuxOfflineChecks
{
    private const string Origin = "https://media.fixture.invalid";
    private const string Fragmented = "+empty_moov+default_base_moof+frag_keyframe";
    private const string LocalInputFormats = "mov,mpegts,matroska,webm";
    private const string SegmentPlaylist = "#EXTM3U\n#EXT-X-TARGETDURATION:2\n#EXTINF:1.2,\nsegment.ts\n#EXT-X-ENDLIST\n";

    internal static async Task Run(string path, string ffmpeg, string ffprobe)
    {
        var folder = new DirectoryInfo(Path.GetFullPath(path));
        if (!folder.Exists || folder.Attributes.HasFlag(FileAttributes.ReparsePoint))
            throw new IOException("The FFmpeg checks require an existing local test folder.");
        ffmpeg = MediaMuxer.LocalExecutable(ffmpeg);
        ffprobe = Path.GetFullPath(ffprobe);
        if (ffmpeg.Length == 0 || !Path.GetFileName(ffprobe).Equals("ffprobe.exe", StringComparison.OrdinalIgnoreCase) ||
            !File.Exists(ffprobe) || new DriveInfo(Path.GetPathRoot(ffprobe)!).DriveType != DriveType.Fixed)
            throw new IOException("The FFmpeg checks require local ffmpeg.exe and ffprobe.exe.");

        string[] files = ["video.mp4", "audio.mp4", "video.ts", "audio.ts", "hls.mkv", "dash.mkv", "dash-all.mkv"];
        var prefix = Path.Combine(folder.FullName, "mtdl-mux-check-" + Guid.NewGuid().ToString("N"));
        string FileFor(string name) => prefix + "-" + name;
        var directoryNames = Directory.GetDirectories(folder.FullName);
        var priorScratch = Directory.GetFiles(folder.FullName, "mtdl-media-*");
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = deadline.Token;
        try
        {
            await Encode(FileFor("video.mp4"), "testsrc2=size=128x72:rate=25",
                ["-an", "-c:v", "libx264", "-pix_fmt", "yuv420p", "-preset", "ultrafast", "-g", "15"]);
            await Encode(FileFor("audio.mp4"), "sine=frequency=523:sample_rate=48000",
                ["-vn", "-c:a", "aac", "-b:a", "96k"]);
            await ToTransportStream(FileFor("video.mp4"), FileFor("video.ts"));
            await ToTransportStream(FileFor("audio.mp4"), FileFor("audio.ts"));

            var hls = new Dictionary<string, byte[]>
            {
                ["/master.m3u8"] = Encoding.UTF8.GetBytes("""
                    #EXTM3U
                    #EXT-X-MEDIA:TYPE=AUDIO,GROUP-ID="main",NAME="Deutsch",LANGUAGE="de",DEFAULT=YES,AUTOSELECT=YES,URI="audio/index.m3u8"
                    #EXT-X-STREAM-INF:BANDWIDTH=150000,RESOLUTION=128x72,AUDIO="main"
                    video/index.m3u8
                    """),
                ["/video/index.m3u8"] = Encoding.UTF8.GetBytes(SegmentPlaylist),
                ["/audio/index.m3u8"] = Encoding.UTF8.GetBytes(SegmentPlaylist),
                ["/video/segment.ts"] = await File.ReadAllBytesAsync(FileFor("video.ts"), token),
                ["/audio/segment.ts"] = await File.ReadAllBytesAsync(FileFor("audio.ts"), token)
            };
            using (var fixture = new MediaFixture(hls))
            using (var client = new HttpClient(fixture))
            {
                var hlsUrl = new Uri(Origin + "/master.m3u8");
                var preview = await Hls.Inspect(client, hlsUrl, 0, ffmpeg, token, audioLanguage: "de");
                HlsTransferAttempt? receipt = null;
                var name = await Hls.Save(client, hlsUrl.AbsoluteUri, FileFor("hls.mkv"), (_, _) => { }, token,
                    ffmpeg: ffmpeg, audioLanguage: "de", expectedRevision: preview.Revision, observed: value => receipt = value);
                if (preview is not { SeparateAudio: true, AudioLanguage: "de", Revision.Length: 64 } ||
                    !name.EndsWith(".mkv", StringComparison.OrdinalIgnoreCase) ||
                    receipt is not { Outcome: "completed", Phase: "mux", Tracks: [{ CompletedSegments: 1 }, { CompletedSegments: 1 }] })
                    throw new IOException("HLS did not finish the reviewed separate video and audio renditions.");
                fixture.RequireRequests("/video/segment.ts", "/audio/segment.ts");
            }
            await VerifyMux("hls.mkv", "video.ts", "audio.ts", periods: 1);

            var dash = new Dictionary<string, byte[]>();
            AddFragmentedTrack(dash, "video", await File.ReadAllBytesAsync(FileFor("video.mp4"), token));
            AddFragmentedTrack(dash, "audio", await File.ReadAllBytesAsync(FileFor("audio.mp4"), token));
            foreach (bool joined in new[] { false, true })
            {
                var sections = joined ? Period("one", "PT0S") + Period("two", "PT1.2S") : Period("one", "PT0S");
                dash["/movie.mpd"] = Encoding.UTF8.GetBytes($"""
                    <MPD xmlns="urn:mpeg:dash:schema:mpd:2011" type="static" mediaPresentationDuration="{(joined ? "PT2.4S" : "PT1.2S")}">
                    {sections}
                    </MPD>
                    """);
                var dashUrl = new Uri(Origin + "/movie.mpd");
                using var fixture = new MediaFixture(dash);
                using var client = new HttpClient(fixture);
                var preview = await Dash.Inspect(client, dashUrl, 0, null, ffmpeg, token, language: "de", allPeriods: joined);
                DashTransferAttempt? receipt = null;
                string output = joined ? "dash-all.mkv" : "dash.mkv";
                var name = await Dash.Save(client, dashUrl.AbsoluteUri, FileFor(output), (_, _) => { }, token,
                    null, 0, 0, null, ffmpeg, language: "de", allPeriods: joined, expectedRevision: preview.Revision,
                    observed: value => receipt = value);
                int periods = joined ? 2 : 1;
                if (preview is not { RequiresFfmpeg: true, FfmpegConfigured: true, Audio.Language: "de", Revision.Length: 64 } ||
                    !name.EndsWith(".mkv", StringComparison.OrdinalIgnoreCase) ||
                    receipt is not { Outcome: "media-complete" } || receipt.CompletedSegments != 4 * periods)
                    throw new IOException("DASH did not write all reviewed video and audio segments.");
                fixture.RequireRequests(Enumerable.Range(0, periods).SelectMany(_ =>
                    new[] { "/video/init.mp4", "/video/chunk.m4s", "/audio/init.mp4", "/audio/chunk.m4s" }).ToArray());
                await VerifyMux(output, "video.mp4", "audio.mp4", periods);
            }
        }
        finally
        {
            foreach (string file in files) File.Delete(FileFor(file));
        }
        if (!Directory.GetDirectories(folder.FullName).ToHashSet(StringComparer.OrdinalIgnoreCase).SetEquals(directoryNames) ||
            !Directory.GetFiles(folder.FullName, "mtdl-media-*").ToHashSet(StringComparer.OrdinalIgnoreCase).SetEquals(priorScratch))
            throw new IOException("The mux left temporary files or changed the test folder layout.");

        Task<string> Encode(string target, string source, string[] options) => RunLocal(ffmpeg, folder.FullName, token,
            ["-hide_banner", "-nostdin", "-loglevel", "error", "-n", "-f", "lavfi", "-i", source, "-t", "1.2",
                .. options, "-movflags", Fragmented, "-f", "mp4", target]);

        Task<string> ToTransportStream(string track, string target) => RunLocal(ffmpeg, folder.FullName, token,
            ["-hide_banner", "-nostdin", "-loglevel", "error", "-n", "-protocol_whitelist", "file",
                "-format_whitelist", "mov", "-i", track, "-c", "copy", "-f", "mpegts", target]);

        async Task VerifyMux(string output, string inputVideo, string inputAudio, int periods)
        {
            var result = await Probe(output);
            var video = (await Probe(inputVideo)).Streams.Single();
            var audio = (await Probe(inputAudio)).Streams.Single();
            var inputAudioPackets = await AudioPackets(inputAudio);
            var beforeBoundary = inputAudioPackets.TakeWhile(packet => packet.Dts < 1.2).ToArray();
            int expectedAudioPackets = periods == 1 ? audio.Packets : audio.Packets + beforeBoundary.Length;
            if (!result.Format.Contains("matroska", StringComparison.Ordinal) ||
                result.Streams is not [{ Type: "video", Codec: "h264" } actualVideo, { Type: "audio", Codec: "aac" } actualAudio] ||
                actualVideo.Packets != video.Packets * periods || actualAudio.Packets != expectedAudioPackets ||
                Math.Abs(result.Duration - 1.2 * periods) > .12 || Math.Abs(actualVideo.Start - actualAudio.Start) > .05)
                throw new IOException($"{output}: unexpected streams, packet counts or timing ({result.Duration:F3} s).");

            if (periods == 1)
            {
                if (await DecodedHash(output, "v", "rawvideo") != await DecodedHash(inputVideo, "v", "rawvideo") ||
                    await DecodedHash(output, "a", "pcm_s16le") != await DecodedHash(inputAudio, "a", "pcm_s16le"))
                    throw new IOException($"{output}: decoded picture or audio differs from the input.");
            }
            else
            {
                await DecodedHash(output, "v", "rawvideo");
                await DecodedHash(output, "a", "pcm_s16le");
                var joinedAudio = await AudioPackets(output);
                if (beforeBoundary.Length >= inputAudioPackets.Length ||
                    !joinedAudio.Select(packet => packet.Hash)
                        .SequenceEqual(beforeBoundary.Concat(inputAudioPackets).Select(packet => packet.Hash)) ||
                    joinedAudio.Zip(joinedAudio.Skip(1)).Any(pair => pair.First.Dts >= pair.Second.Dts))
                    throw new IOException("DASH must discard only the AAC packets past the period boundary and keep audio timestamps increasing.");
            }
            Console.WriteLine(FormattableString.Invariant($"{output}: H.264 video ({actualVideo.Packets} packets) and AAC audio ({actualAudio.Packets} packets), {result.Duration:F3} s, starts {actualVideo.Start:F3}/{actualAudio.Start:F3} s."));
        }

        async Task<string> DecodedHash(string file, string stream, string codec)
        {
            var hash = await RunLocal(ffmpeg, folder.FullName, token,
                ["-hide_banner", "-nostdin", "-loglevel", "error", "-xerror", "-protocol_whitelist", "file",
                    "-format_whitelist", LocalInputFormats, "-i", FileFor(file), "-map", $"0:{stream}:0",
                    "-fps_mode", "passthrough", "-c", codec, "-f", "hash", "-hash", "sha256", "pipe:1"]);
            if (!hash.Trim().StartsWith("SHA256=", StringComparison.Ordinal))
                throw new IOException("The FFmpeg decoder did not produce a stream hash.");
            return hash.Trim();
        }

        async Task<(StreamInfo[] Streams, string Format, double Duration)> Probe(string file)
        {
            var output = await RunLocal(ffprobe, folder.FullName, token,
                ["-hide_banner", "-v", "error", "-protocol_whitelist", "file", "-format_whitelist", LocalInputFormats,
                    "-count_packets", "-show_entries", "stream=codec_type,codec_name,nb_read_packets,start_time:format=format_name,duration",
                    "-of", "json", FileFor(file)]);
            using var document = JsonDocument.Parse(output);
            var root = document.RootElement;
            var streams = root.GetProperty("streams").EnumerateArray().Select(stream => new StreamInfo(
                stream.GetProperty("codec_type").GetString()!, stream.GetProperty("codec_name").GetString()!,
                int.Parse(stream.GetProperty("nb_read_packets").GetString()!, CultureInfo.InvariantCulture),
                double.Parse(stream.GetProperty("start_time").GetString()!, CultureInfo.InvariantCulture))).ToArray();
            var format = root.GetProperty("format");
            return (streams, format.GetProperty("format_name").GetString()!,
                double.Parse(format.GetProperty("duration").GetString()!, CultureInfo.InvariantCulture));
        }

        async Task<(double Dts, string Hash)[]> AudioPackets(string file)
        {
            var output = await RunLocal(ffprobe, folder.FullName, token,
                ["-v", "error", "-protocol_whitelist", "file", "-format_whitelist", LocalInputFormats,
                    "-select_streams", "a:0", "-show_packets", "-show_data_hash", "sha256",
                    "-show_entries", "packet=dts_time,data_hash", "-of", "json", FileFor(file)]);
            using var document = JsonDocument.Parse(output);
            return document.RootElement.GetProperty("packets").EnumerateArray().Select(packet => (
                double.Parse(packet.GetProperty("dts_time").GetString()!, CultureInfo.InvariantCulture),
                packet.GetProperty("data_hash").GetString()!)).ToArray();
        }
    }

    private sealed record StreamInfo(string Type, string Codec, int Packets, double Start);

    private static string Period(string id, string start) => $"""
        <Period id="{id}" start="{start}" duration="PT1.2S">
          <AdaptationSet mimeType="video/mp4">
            <Representation id="video" codecs="avc1" height="72" bandwidth="150000">
              <SegmentList><Initialization sourceURL="video/init.mp4"/><SegmentURL media="video/chunk.m4s"/></SegmentList>
            </Representation>
          </AdaptationSet>
          <AdaptationSet mimeType="audio/mp4" lang="de">
            <Representation id="audio" codecs="mp4a.40.2" bandwidth="96000">
              <SegmentList><Initialization sourceURL="audio/init.mp4"/><SegmentURL media="audio/chunk.m4s"/></SegmentList>
            </Representation>
          </AdaptationSet>
        </Period>
        """;

    private static void AddFragmentedTrack(Dictionary<string, byte[]> fixture, string track, byte[] data)
    {
        for (int index = 0; index <= data.Length - 8;)
        {
            uint length = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(index, 4));
            if (length < 8 || length > data.Length - index) break;
            if (data.AsSpan(index + 4, 4).SequenceEqual("moof"u8))
            {
                fixture.Add($"/{track}/init.mp4", data[..index]);
                fixture.Add($"/{track}/chunk.m4s", data[index..]);
                return;
            }
            index += (int)length;
        }
        throw new IOException($"Could not locate the first MP4 fragment in {track}.");
    }

    internal static async Task<string> RunLocal(string executable, string folder, CancellationToken token, string[] arguments)
    {
        token.ThrowIfCancellationRequested();
        var options = new ProcessStartInfo(executable)
        {
            UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = folder,
            RedirectStandardOutput = true, RedirectStandardError = true
        };
        foreach (string argument in arguments) options.ArgumentList.Add(argument);
        using var process = Process.Start(options) ?? throw new IOException("Could not launch the local media tool.");
        var output = process.StandardOutput.ReadToEndAsync(token);
        var errors = process.StandardError.ReadToEndAsync(token);
        try
        {
            await process.WaitForExitAsync(token);
            if (process.ExitCode != 0)
                throw new IOException($"{Path.GetFileName(executable)} exited with code {process.ExitCode}: {await errors}");
            return await output;
        }
        finally
        {
            if (!process.HasExited) process.Kill();
            await Task.WhenAll((Task)output, errors).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
    }

    private sealed class MediaFixture(Dictionary<string, byte[]> files) : HttpMessageHandler
    {
        private readonly List<string> mediaRequests = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (request.Method != HttpMethod.Get || request.RequestUri is not { Scheme: "https", Host: "media.fixture.invalid", Query: "" } uri ||
                !files.TryGetValue(uri.AbsolutePath, out var bytes))
                throw new InvalidOperationException("An unexpected address reached the in-memory media fixture.");
            if (uri.AbsolutePath.EndsWith(".ts") || uri.AbsolutePath.EndsWith(".mp4") || uri.AbsolutePath.EndsWith(".m4s"))
                mediaRequests.Add(uri.AbsolutePath);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            { RequestMessage = request, Content = new ByteArrayContent(bytes) });
        }

        internal void RequireRequests(params string[] expected)
        {
            if (!mediaRequests.SequenceEqual(expected))
                throw new IOException("Track assembly requested unexpected media segments or used the wrong order.");
        }
    }
}
