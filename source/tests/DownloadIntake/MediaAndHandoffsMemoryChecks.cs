using System.Net;
using MultiTunnelDL.Core;

internal static class MediaAndHandoffsMemoryChecks
{
    internal static Task Run(string directory, string suite) => NzbLoopbackOfflineChecks.WithEmptyStorage(directory, async folder =>
    {
        string[] files = suite switch
        {
            "handoffs" => ["limewire-upload.bin", "multipart.bin"],
            "dash" => ["dash-audio-range.part", "dash-interrupted-range.part", "dash-segment-cooldown.part",
                "dash-subtitle.part", "dash-combined.vtt", "dash-signature.mp4"],
            "hls" => ["hls-encryption-vod", "hls-encryption-map", "hls-encryption-ranges", "hls-unconfirmed-range",
                "hls-provider-cooldown", "hls-unsupported", "live.ts.tmp", "interrupted-hls.part", "delayed-live.ts.tmp",
                "hls-stalled-body.part", "parallel.ts.tmp", "parallel.ts.tmp.failed", "hls-audio-revision.part"],
            "api" or "tor" => [],
            _ => throw new FormatException("Unknown media test.")
        };
        if (files.Any(file => Path.Exists(Path.Combine(folder, file))))
            throw new IOException("The offline media test needs free fixture filenames.");
        try
        {
            switch (suite)
            {
                case "handoffs":
                    await FeatureBatchChecks.RunLinkAndUploadFixtures(folder);
                    break;
                case "dash":
                    await DashChecks.Run(folder);
                    break;
                case "hls":
                    await FeatureBatchChecks.RunHlsSegmentFixtures(folder);
                    await VerifyHlsAudioRevision(Path.Combine(folder, "hls-audio-revision.part"));
                    break;
                case "api":
                    await LocalTaskApiChecks.Run();
                    break;
                case "tor":
                    await TorShareOfflineChecks.Run(folder);
                    break;
            }
            Console.WriteLine($"Offline fixtures passed for {suite}.");
        }
        finally
        {
            foreach (string file in files) File.Delete(Path.Combine(folder, file));
        }
    });

    private static async Task VerifyHlsAudioRevision(string output)
    {
        using var fixture = new AudioFixture();
        using var http = new HttpClient(fixture);
        var url = new Uri("https://fixture.invalid/master.m3u8");
        var initial = await Hls.Inspect(http, url, 720, null, default);
        fixture.AudioName = "Alternate mix";
        var changed = await Hls.Inspect(http, url, 720, null, default);
        if (initial is not { AudioName: "Default mix", AudioLanguage: "en", Revision.Length: 64 } ||
            changed is not { AudioName: "Alternate mix", AudioLanguage: "en" } || initial.Revision == changed.Revision)
            throw new InvalidOperationException($"The HLS preview must pin the actual audio rendition name even when its language and paths match. Observed {initial.Revision}, then {changed.Revision}.");

        HlsTransferAttempt? receipt = null;
        try
        {
            await Hls.Save(http, url.AbsoluteUri, output, (_, _) => {}, default, maximumHeight: 720,
                expectedRevision: initial.Revision, observed: value => receipt = value);
            throw new InvalidOperationException("The old HLS revision accepted the changed rendition.");
        }
        catch (HlsPreviewChangedException) when (!Path.Exists(output) && fixture.SegmentRequests == 0 &&
            receipt is { Outcome: "preview-changed", Phase: "selection" }) { }

        var result = await Hls.Save(http, url.AbsoluteUri, output, (_, _) => {}, default, maximumHeight: 720,
            expectedRevision: changed.Revision);
        if (result != "video.ts" || fixture.SegmentRequests != 1 || await File.ReadAllTextAsync(output) != "fixture segment")
            throw new InvalidOperationException("The new preview must allow exactly the selected HLS segment.");

        File.Delete(output);
        fixture.AudioName = "Default mix";
        const string oldJobRevision = "01d4fda58b5e1565cf976509f5914c6c4fd300de67e476692ab3cd28d9f2dfac";
        await Hls.Save(http, url.AbsoluteUri, output, (_, _) => {}, default, maximumHeight: 720, expectedRevision: oldJobRevision);
        if (fixture.SegmentRequests != 2 || await File.ReadAllTextAsync(output) != "fixture segment")
            throw new InvalidOperationException("An existing HLS job must remain usable with its original revision.");
    }

    private sealed class AudioFixture : HttpMessageHandler
    {
        internal string AudioName { get; set; } = "Default mix";
        internal int SegmentRequests { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            string body = request.RequestUri!.AbsolutePath switch
            {
                "/master.m3u8" => $"""
                    #EXTM3U
                    #EXT-X-MEDIA:TYPE=AUDIO,GROUP-ID="main",NAME="{AudioName}",LANGUAGE="en",DEFAULT=YES,AUTOSELECT=YES
                    #EXT-X-STREAM-INF:BANDWIDTH=1000000,RESOLUTION=1280x720,AUDIO="main"
                    video.m3u8
                    """,
                "/video.m3u8" => "#EXTM3U\n#EXTINF:1.0,\nvideo.ts\n#EXT-X-ENDLIST\n",
                "/video.ts" => "fixture segment",
                _ => throw new InvalidOperationException("Unexpected HLS fixture path.")
            };
            if (request.RequestUri.AbsolutePath == "/video.ts") SegmentRequests++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            { RequestMessage = request, Content = new StringContent(body) });
        }
    }
}
