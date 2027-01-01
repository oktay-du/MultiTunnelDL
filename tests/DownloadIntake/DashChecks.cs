using System.Buffers.Binary;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using MultiTunnelDL.Core;

internal static class DashChecks
{
    private const string TemplateManifest = """
        <MPD xmlns="urn:mpeg:dash:schema:mpd:2011" mediaPresentationDuration="PT6S">
          <BaseURL>assets/</BaseURL>
          <Period>
            <AdaptationSet mimeType="video/mp4">
              <SegmentTemplate media="$RepresentationID$/chunk-$Number%03d$-$Time$.m4s" initialization="$RepresentationID$/init.mp4"
                timescale="10" startNumber="7">
                <SegmentTimeline><S t="0" d="20" r="-1"/></SegmentTimeline>
              </SegmentTemplate>
              <Representation id="large" height="1080" bandwidth="2000"/>
              <Representation id="small" height="720" bandwidth="1000"/>
            </AdaptationSet>
          </Period>
        </MPD>
        """;

    private const string ByteRangeManifest = """
        <MPD xmlns="urn:mpeg:dash:schema:mpd:2011" type="static">
          <Period>
            <AdaptationSet mimeType="audio/mp4">
              <Representation id="a" bandwidth="1000">
                <BaseURL>audio.m4a</BaseURL>
                <SegmentList>
                  <Initialization range="0-3"/>
                  <SegmentURL mediaRange="8-11"/>
                  <SegmentURL mediaRange="16-19"/>
                </SegmentList>
              </Representation>
            </AdaptationSet>
          </Period>
        </MPD>
        """;

    internal static async Task Run(string directory)
    {
        var uri = new Uri("https://media.example.invalid/folder/stream.mpd");
        var presentation = Dash.Parse(uri, Encoding.UTF8.GetBytes(TemplateManifest), 720);
        var video = presentation.Video ?? throw new IOException("DASH fixture did not select the video track.");
        var expected = new[] { "init.mp4", "chunk-007-0.m4s", "chunk-008-20.m4s", "chunk-009-40.m4s" }
            .Select(name => new Uri(uri, "assets/small/" + name));
        if (presentation.Audio is not null || !video.Segments.Select(item => item.Address).SequenceEqual(expected))
            throw new IOException("DASH representation selection or inherited segment timing changed.");

        Reject(TemplateManifest.Replace("<Period>", "<Period/><Period>", StringComparison.Ordinal));
        Reject(TemplateManifest.Replace("<Period>", "<Period><ContentProtection/>", StringComparison.Ordinal));
        Reject(TemplateManifest.Replace("mediaPresentationDuration", "type=\"dynamic\" mediaPresentationDuration", StringComparison.Ordinal));
        Reject("<!DOCTYPE MPD SYSTEM \"file:///adguard.xml\">" + TemplateManifest);
        Reject(TemplateManifest.Replace("assets/", "http://media.example.invalid/assets/", StringComparison.Ordinal));

        var mediaAndCaptions = TemplateManifest.Replace("</Period>", """
            <AdaptationSet mimeType="audio/mp4" lang="de"><Role value="main"/><Representation id="a"><BaseURL>audio.m4a</BaseURL></Representation></AdaptationSet>
            <AdaptationSet mimeType="audio/mp4" lang="pt-BR"><Label>Português</Label><Representation id="pt"><BaseURL>audio-pt.m4a</BaseURL></Representation></AdaptationSet>
            <AdaptationSet mimeType="text/vtt" lang="en"><Representation id="s"><BaseURL>text.vtt</BaseURL></Representation></AdaptationSet>
            </Period>
            """, StringComparison.Ordinal);
        using var handler = new Fixture();
        using var client = new HttpClient(handler);
        var target = Path.Combine(directory, "dash-audio-range.part");
        long progressed = 0;
        DashTransferAttempt? lastAttempt = null;
        var name = await Dash.Save(client, uri.AbsoluteUri, target, (count, _) => progressed = count,
            default, null, 0, 1, DownloadHttpHeaders.Parse("https://media.example.invalid Accept-Language: de-DE"), "",
            observed: attempt => lastAttempt = attempt);
        if (name != "stream.m4a" || progressed != 12 ||
            !File.ReadAllBytes(target).AsSpan().SequenceEqual("initbodylast"u8) ||
            !handler.Ranges.SequenceEqual([(0L, 3L), (8L, 11L), (8L, 11L), (16L, 19L)]))
            throw new IOException("DASH ranges, retry or output order changed.");
        if (lastAttempt is not { Outcome: "media-complete", PlannedSegments: 3, CompletedSegments: 3, RetriedSegments: 1, AcceptedBytes: 12,
            LastPeriod: 1, Periods: [{ Period: 1, PlannedSegments: 3, CompletedSegments: 3, Retries: 1, AcceptedBytes: 12 }] })
            throw new IOException("The replay receipt must count only completely accepted byte ranges.");
        handler.InterruptSecondRange = true;
        string interrupted = Path.Combine(directory, "dash-interrupted-range.part");
        try
        {
            await Dash.Save(client, uri.AbsoluteUri, interrupted, (_, _) => { }, default, null, 0, 0,
                DownloadHttpHeaders.Parse("https://media.example.invalid Accept-Language: de-DE"), "",
                observed: attempt => lastAttempt = attempt);
            throw new InvalidOperationException("An incomplete media segment was accepted.");
        }
        catch (EndOfStreamException) { }
        if (lastAttempt is not { Outcome: "failed", Phase: "segments", CompletedSegments: 1, AcceptedBytes: 4 } ||
            !File.ReadAllBytes(interrupted).AsSpan().SequenceEqual("init"u8))
            throw new IOException("An incomplete media segment must not keep its unverified suffix.");
        handler.InterruptSecondRange = false;
        handler.ThrottleSecondRange = true;
        int beforeThrottle = handler.Ranges.Count;
        var cooled = Path.Combine(directory, "dash-segment-cooldown.part");
        try
        {
            await Dash.Save(client, uri.AbsoluteUri, cooled, (_, _) => { }, default, null, 0, 3,
                DownloadHttpHeaders.Parse("https://media.example.invalid Accept-Language: de-DE"), "",
                observed: attempt => lastAttempt = attempt);
            throw new InvalidOperationException("A DASH segment retry exceeded the provider waiting time.");
        }
        catch (ProviderFailureException error) when (error.Failure is { HttpStatus: 503, RetryAt: { } retry } && retry > DateTimeOffset.UtcNow) { }
        if (lastAttempt is not { Outcome: "provider-cooldown", HttpStatus: 503, CompletedSegments: 1, RetriedSegments: 0 } ||
            !handler.Ranges.Skip(beforeThrottle).SequenceEqual([(0L, 3L), (8L, 11L)]))
            throw new IOException("A DASH cooldown triggered another segment attempt or lost its status evidence.");
        handler.ThrottleSecondRange = false;
        handler.Manifest = mediaAndCaptions;
        var summary = await Dash.Inspect(client, uri, 720, null, "", default);
        if (!summary.RequiresFfmpeg || summary.Video?.Height != 720 || summary.Audio?.Language != "de" || summary.OutputName != "stream.mkv")
            throw new IOException("DASH preview did not distinguish the required muxer and selected tracks.");
        var subtitle = await Dash.Inspect(client, uri, 720, null, "", default, "subtitle");
        if (subtitle.RequiresFfmpeg || subtitle.Subtitle?.Language != "en" || subtitle.OutputName != "stream.vtt")
            throw new IOException("DASH did not prepare a separate WebVTT export.");
        var portuguese = await Dash.Inspect(client, uri, 720, null, "", default, "audio", "PT");
        if (portuguese.Audio is not { Language: "pt-br", Label: "Português" } || portuguese.RequestedLanguage != "pt" ||
            portuguese.OutputName != "stream.pt-br.m4a" || portuguese.Languages.Length != 3 ||
            Dash.Key("input", "audio", "pt", null) == Dash.Key("input", "audio", "de", null))
            throw new IOException("DASH audio language options, matching or deduplication changed.");
        try
        {
            _ = await Dash.Inspect(client, uri, 720, null, "", default, "subtitle", "de");
            throw new InvalidOperationException("An explicit language must not select an unrelated DASH subtitle.");
        }
        catch (FormatException) { }

        var vttTarget = Path.Combine(directory, "dash-subtitle.part");
        if (subtitle.Revision is not { Length: 64 } reviewed) throw new IOException("DASH preview revision was missing.");
        int beforeMismatch = handler.MediaPaths.Count;
        handler.Manifest = mediaAndCaptions.Replace("text.vtt", "changed.vtt", StringComparison.Ordinal);
        try
        {
            await Dash.Save(client, uri.AbsoluteUri, vttTarget, (_, _) => { }, default, null, 0, 0, null, "", "subtitle",
                expectedRevision: reviewed);
            throw new InvalidOperationException("DASH fetched media after the reviewed manifest changed.");
        }
        catch (DashPreviewChangedException) { }
        if (handler.MediaPaths.Count != beforeMismatch || File.Exists(vttTarget))
            throw new IOException("A changed DASH preview must fail before requesting media or creating output.");
        handler.Manifest = mediaAndCaptions;
        name = await Dash.Save(client, uri.AbsoluteUri, vttTarget, (_, _) => { }, default, null, 0, 0, null, "", "subtitle",
            expectedRevision: reviewed);
        if (name != "stream.vtt" || !File.ReadAllBytes(vttTarget).AsSpan().SequenceEqual("WEBVTT\n\n"u8))
            throw new IOException("DASH WebVTT download did not preserve its bytes.");
        handler.Manifest = """
            <MPD xmlns="urn:mpeg:dash:schema:mpd:2011" type="static" mediaPresentationDuration="PT9S">
              <Period id="first">
                <AdaptationSet mimeType="text/vtt" lang="en"><Representation><BaseURL>first.vtt</BaseURL></Representation></AdaptationSet>
              </Period>
              <Period id="second" start="PT3S">
                <AdaptationSet mimeType="text/vtt" lang="de"><Representation><BaseURL>second.vtt</BaseURL></Representation></AdaptationSet>
              </Period>
            </MPD>
            """;
        int before = handler.MediaPaths.Count;
        var overview = await Dash.Inspect(client, uri, 720, null, "", default, "subtitle");
        if (overview is not { RequiresPeriodSelection: true, Periods: [{ Number: 1, Id: "first" }, { Number: 2, Id: "second" }] } ||
            overview.Periods[1].Start != TimeSpan.FromSeconds(3) || overview.Periods[1].Duration != TimeSpan.FromSeconds(6) ||
            handler.MediaPaths.Count != before)
            throw new IOException("DASH preview must report resolved periods without reading media.");
        try
        {
            await Dash.Save(client, uri.AbsoluteUri, vttTarget, (_, _) => { }, default, null, 0, 0, null, "", "subtitle");
            throw new InvalidOperationException("DASH must require a period for an ambiguous multi-period export.");
        }
        catch (FormatException) { }
        name = await Dash.Save(client, uri.AbsoluteUri, vttTarget, (_, _) => { }, default, null, 0, 0, null, "", "subtitle",
            language: "de", period: 2);
        if (name != "stream.p02.de.vtt" || handler.MediaPaths.Skip(before).Single() != "/folder/second.vtt")
            throw new IOException("DASH must request only the selected period's subtitle.");
        Reject(handler.Manifest.Replace("start=\"PT3S\"", "start=\"PT3S\" duration=\"PT7S\"", StringComparison.Ordinal), preview: true);
        Reject(handler.Manifest, allPeriods: true);
        handler.Manifest = handler.Manifest.Replace("lang=\"de\"", "lang=\"en\"", StringComparison.Ordinal);
        handler.Subtitles["/folder/first.vtt"] = "WEBVTT\n\nstart\n00:00.250 --> 00:01.250\nfirst <00:00.500>cue\n\n";
        handler.Subtitles["/folder/second.vtt"] = "WEBVTT\n\nnext\n00:00.500 --> 00:02.000 align:start\nsecond\n\n";
        before = handler.MediaPaths.Count;
        var full = await Dash.Inspect(client, uri, 720, null, "", default, "subtitle", language: "en", allPeriods: true);
        if (full is not { AllPeriods: true, RequiresPeriodSelection: false, Subtitle.SegmentRequests: 2, RequiresFfmpeg: false } ||
            handler.MediaPaths.Count != before || Dash.Key("input", "subtitle", "en", null, allPeriods: true) == Dash.Key("input", "subtitle", "en", 1))
            throw new IOException("DASH whole-presentation preview must cover both subtitle parts without reading media.");
        var fullPath = Path.Combine(directory, "dash-combined.vtt");
        await Dash.Save(client, uri.AbsoluteUri, fullPath, (_, _) => { }, default, null, 0, 0, null, "", "subtitle",
            language: "en", allPeriods: true);
        var subtitles = await File.ReadAllTextAsync(fullPath);
        if (!handler.MediaPaths.Skip(before).SequenceEqual(["/folder/first.vtt", "/folder/second.vtt"]) ||
            !subtitles.Contains("00:00:03.500 --> 00:00:05.000 align:start\nsecond", StringComparison.Ordinal) ||
            !subtitles.Contains("<00:00:00.500>cue", StringComparison.Ordinal) || subtitles.IndexOf("WEBVTT", 6, StringComparison.Ordinal) >= 0)
            throw new IOException("DASH joined subtitle cue offsets, settings or file header were incorrect.");
        await CheckMp4Signatures(directory);
        handler.Manifest = ByteRangeManifest;
        handler.IgnoreRange = true;
        try
        {
            await Dash.Save(client, uri.AbsoluteUri, target, (_, _) => { }, default, null, 0, 0, null, "");
            throw new InvalidOperationException("DASH accepted a server that ignored Range.");
        }
        catch (FormatException) when (new FileInfo(target).Length == 0) { }

        void Reject(string manifest, bool preview = false, bool allPeriods = false)
        {
            try
            {
                _ = Dash.Parse(uri, Encoding.UTF8.GetBytes(manifest), 0, preview: preview, allPeriods: allPeriods);
                throw new InvalidOperationException("DASH accepted an unsupported manifest.");
            }
            catch (FormatException) { }
        }
    }

    private static async Task CheckMp4Signatures(string directory)
    {
        var path = Path.Combine(directory, "dash-signature.mp4");
        await File.WriteAllBytesAsync(path, Track(90_000, 1));
        var original = await MediaMuxer.ReadMp4Signature(path, video: true, default);
        await File.WriteAllBytesAsync(path, Track(90_000, 2));
        var differentDescription = await MediaMuxer.ReadMp4Signature(path, video: true, default);
        await File.WriteAllBytesAsync(path, Track(48_000, 1));
        var differentTimebase = await MediaMuxer.ReadMp4Signature(path, video: true, default);
        if (original.Timescale != differentDescription.Timescale || original.SampleDescription == differentDescription.SampleDescription ||
            original.Timescale == differentTimebase.Timescale || original.SampleDescription != differentTimebase.SampleDescription)
            throw new IOException("DASH MP4 signatures must include the track timebase and sample description separately.");

        static byte[] Track(uint timescale, byte configuration)
        {
            byte[] mediaHeader = new byte[24];
            BinaryPrimitives.WriteUInt32BigEndian(mediaHeader.AsSpan(12), timescale);
            byte[] handler = new byte[12];
            "vide"u8.CopyTo(handler.AsSpan(8));
            byte[] description = Box("stsd", [0, 0, 0, 0, 0, 0, 0, 1, .. Box("avc1", [configuration])]);
            return Box("moov", Box("trak", Box("mdia", [.. Box("mdhd", mediaHeader), .. Box("hdlr", handler),
                .. Box("minf", Box("stbl", description))])));
        }

        static byte[] Box(string name, byte[] contents)
        {
            byte[] bytes = new byte[8 + contents.Length];
            BinaryPrimitives.WriteInt32BigEndian(bytes, bytes.Length);
            Encoding.ASCII.GetBytes(name).CopyTo(bytes, 4);
            contents.CopyTo(bytes, 8);
            return bytes;
        }
    }

    private sealed class Fixture : HttpMessageHandler
    {
        internal List<(long First, long Last)> Ranges { get; } = [];
        internal List<string> MediaPaths { get; } = [];
        internal bool IgnoreRange { get; set; }
        internal bool InterruptSecondRange { get; set; }
        internal bool ThrottleSecondRange { get; set; }
        internal Dictionary<string, string> Subtitles { get; } = new(StringComparer.Ordinal);
        internal string Manifest { get; set; } = ByteRangeManifest;
        private bool transient = true;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            var response = new HttpResponseMessage(HttpStatusCode.OK) { RequestMessage = request };
            var path = request.RequestUri!.AbsolutePath;
            if (!path.EndsWith(".mpd", StringComparison.Ordinal)) MediaPaths.Add(path);
            if (path.EndsWith(".mpd", StringComparison.Ordinal))
                response.Content = new StringContent(Manifest);
            else if (path.EndsWith(".vtt", StringComparison.Ordinal))
                response.Content = new ByteArrayContent(Encoding.UTF8.GetBytes(Subtitles.GetValueOrDefault(path, "WEBVTT\n\n")));
            else if (IgnoreRange)
                response.Content = new StringContent("not a byte range");
            else
            {
                var range = request.Headers.Range!.Ranges.Single();
                long first = range.From!.Value;
                long last = range.To!.Value;
                Ranges.Add((first, last));
                if (!request.Headers.AcceptLanguage.Any(item => item.Value == "de-DE"))
                    throw new IOException("The chosen origin header was not applied to DASH segments.");
                if (first == 8 && ThrottleSecondRange)
                {
                    response.StatusCode = HttpStatusCode.ServiceUnavailable;
                    response.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromMinutes(1));
                }
                else if (first == 8 && transient)
                {
                    transient = false;
                    response.StatusCode = HttpStatusCode.ServiceUnavailable;
                }
                else
                {
                    response.StatusCode = HttpStatusCode.PartialContent;
                    response.Content = InterruptSecondRange && first == 8
                        ? new StreamContent(new MemoryStream("bo"u8.ToArray()))
                        : new ByteArrayContent("init----body----last"u8.ToArray(), (int)first, (int)(last - first + 1));
                    response.Content.Headers.ContentLength = last - first + 1;
                    response.Content.Headers.ContentRange = new ContentRangeHeaderValue(first, last, 20);
                }
            }
            return Task.FromResult(response);
        }
    }
}
