using System.Text;
using MultiTunnelDL.Core;

internal static class YouTubeIntakeChecks
{
    private const string Canonical = "https://www.youtube.com/watch?v=abcdefghijk";
    private const string Short = "https://youtu.be/abcdefghijk?si=tracking";

    internal static async Task Run(string directory)
    {
        await using var engine = new Engine(false, allowLocalTestProxy: false, offlineFixture: true);
        var disabled = await engine.AnalyzeDownloads([new(Short)], default);
        Assert(disabled.Downloads.Length == 0 && disabled.Issues.Single().Reason.Contains("disabled"), "Disabled intake");
        Reject(() => engine.Add([Short]), "Disabled CLI add");

        var binary = Path.Combine(directory, "yt-dlp.exe");
        // A file is sufficient for settings validation. This fixture must never be executed.
        File.WriteAllText(binary, "settings fixture");
        engine.SaveYouTubeOptions(new(true, binary, 480));
        Assert(Storage.Read().YouTube.MaximumHeight == 480 && Storage.Read().YouTube.Executable == binary, "Stored preferences");
        var analyzed = await engine.AnalyzeDownloads([new(Short), new(Canonical)], default);
        Assert(analyzed.Downloads is [var draft] && draft.Link == Canonical && draft.Kind == "youtube" &&
            analyzed.Issues.Single().Reason.Contains("Double"), "Same video URL deduplicated");
        var plan = engine.PlanDownloads(analyzed.Downloads);
        Assert(!plan.Any(row => row.Routes.Any(route => route.Id == Engine.DirectRoute)), "No direct route");
        engine.QueuePreparedDownloads(analyzed.Downloads, [null], new(StartPaused: true));
        Assert(Storage.Read().Jobs.Single().Url == Canonical, "Stable persisted URL");
        Assert(!engine.YouTubeProtection().Protected, "Unprotected program refused");

        var reply = """
            {"id":"abcdefghijk","title":"Demo","protocol":"https","vcodec":"avc1","acodec":"mp4a","ext":"mp4",
             "url":"https://r1.example.googlevideo.com/videoplayback?sig=sample","http_headers":{"User-Agent":"Fixture","Cookie":"ignored"}}
            """;
        var playable = YouTubeMedia.Parse(Encoding.UTF8.GetBytes(reply), Canonical);
        Assert(playable.Title == "Demo" && playable.Extension == "mp4" && playable.UserAgent == "Fixture", "Parse a muxed HTTPS stream");
        Reject(() => YouTubeMedia.Normalize("https://youtube.com.example/watch?v=abcdefghijk"), "Lookalike source");
        Reject(() => YouTubeMedia.Normalize("https://www.youtube.com/playlist?list=abcdef"), "Playlist source");
        Reject(() => YouTubeMedia.Parse(Encoding.UTF8.GetBytes(reply.Replace("r1.example.googlevideo.com", "googlevideo.com.example")), Canonical),
            "Untrusted media destination");
        Reject(() => YouTubeMedia.Parse(Encoding.UTF8.GetBytes(reply.Replace("mp4a", "none")), Canonical), "Video-only media");
        Console.WriteLine("YouTube opt-in, canonical intake, duplicate handling, route policy and media parsing verified.");
    }

    private static void Assert(bool condition, string check)
    {
        if (!condition) throw new InvalidOperationException(check);
    }

    private static void Reject(Action action, string check)
    {
        try { action(); }
        catch (FormatException) { return; }
        throw new InvalidOperationException("Expected rejection: " + check);
    }
}
