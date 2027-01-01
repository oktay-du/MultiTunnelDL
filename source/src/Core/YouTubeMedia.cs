using System.Text.Json;
using System.Text.RegularExpressions;

namespace MultiTunnelDL.Core;

internal sealed record YouTubeMedia(Uri Address, string Title, string Extension, string? UserAgent, YouTubeMedia.Track? Audio = null,
    string? Muxer = null)
{
    internal sealed record Track(Uri Address, string Extension, string? UserAgent);
    internal static string Normalize(string text)
    {
        if (!Uri.TryCreate(text, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https") ||
            !uri.IsDefaultPort || uri.UserInfo.Length != 0)
            throw new FormatException(I18n.Diagnostic("A link to a single YouTube video is expected.", "47c3fcf7a097"));
        string? id = null;
        if (uri.IdnHost is "youtube.com" or "www.youtube.com" or "m.youtube.com")
        {
            if (uri.AbsolutePath == "/watch")
            {
                var ids = uri.Query.TrimStart('?').Split('&').Where(part => part.StartsWith("v=", StringComparison.Ordinal)).ToArray();
                if (ids.Length == 1) id = ids[0][2..];
            }
            else if (uri.AbsolutePath.StartsWith("/shorts/", StringComparison.Ordinal)) id = uri.AbsolutePath[8..];
        }
        else if (uri.IdnHost == "youtu.be") id = uri.AbsolutePath[1..];
        if (id is null || !Regex.IsMatch(id, @"\A[A-Za-z0-9_-]{11}\z", RegexOptions.CultureInvariant))
            throw new FormatException(I18n.Diagnostic("This link does not contain a valid YouTube video ID.", "26ee29faeeee"));
        return "https://www.youtube.com/watch?v=" + id;
    }

    internal static bool AllowedHost(string host) =>
        new[] { "youtube.com", "youtu.be", "googlevideo.com", "youtubei.googleapis.com", "ytimg.com" }
            .Any(domain => host.Equals(domain, StringComparison.OrdinalIgnoreCase) ||
                host.EndsWith("." + domain, StringComparison.OrdinalIgnoreCase));

    internal static YouTubeMedia Parse(byte[] json, string source, string? muxer = null)
    {
        using var document = JsonDocument.Parse(json);
        var data = document.RootElement;
        if (data.ValueKind != JsonValueKind.Object || data.TryGetProperty("entries", out _) ||
            Field(data, "id") != Normalize(source)[^11..] || Flag(data, "is_live") || Flag(data, "has_drm"))
            throw new FormatException(I18n.Diagnostic("The resolution requires a single public video.", "d654bb54e91d"));
        var title = new string(Field(data, "title").Where(character => !char.IsControl(character)).Take(130).ToArray());
        if (title.Length == 0) title = Field(data, "id");
        if (!string.IsNullOrEmpty(muxer) && data.TryGetProperty("requested_formats", out var formats) &&
            formats.ValueKind == JsonValueKind.Array && formats.GetArrayLength() == 2)
        {
            var video = formats[0];
            var audio = formats[1];
            if (!HasCodec(video, "vcodec") && HasCodec(audio, "vcodec")) (video, audio) = (audio, video);
            if (!HasCodec(video, "vcodec") || HasCodec(video, "acodec") || !HasCodec(audio, "acodec") ||
                HasCodec(audio, "vcodec") || Field(video, "ext") is not ("mp4" or "webm") ||
                Field(audio, "ext") is not ("m4a" or "webm" or "mp4"))
                throw new FormatException(I18n.Diagnostic("yt-dlp did not provide separate image and sound tracks.", "50441243a45e"));
            var picture = ReadTrack(video, UserAgentFor(data));
            return new(picture.Address, title, "mkv", picture.UserAgent, ReadTrack(audio, UserAgentFor(data)), muxer);
        }
        if (!HasCodec(data, "vcodec") || !HasCodec(data, "acodec") || Field(data, "ext") is not ("mp4" or "webm"))
            throw new FormatException(I18n.Diagnostic("No single public HTTPS video stream with image and sound available.", "91d5b7be19f5"));
        var combined = ReadTrack(data, null);
        return new(combined.Address, title, combined.Extension, combined.UserAgent);
    }

    private static Track ReadTrack(JsonElement element, string? agent)
    {
        if (Flag(element, "has_drm") || Field(element, "protocol") != "https" ||
            !Uri.TryCreate(Field(element, "url"), UriKind.Absolute, out var url) || url.Scheme != "https" ||
            !url.IsDefaultPort || url.UserInfo.Length > 0 || !url.IdnHost.EndsWith(".googlevideo.com", StringComparison.OrdinalIgnoreCase))
            throw new FormatException(I18n.Diagnostic("yt-dlp did not provide a usable HTTPS media file from YouTube.", "4ffc188e1892"));
        return new(url, Field(element, "ext"), UserAgentFor(element) ?? agent);
    }

    internal Task<string> SaveSeparate(HttpClient client, string staging, Action<long> progress,
        DownloadPacer pacer, CancellationToken token)
    {
        if (Audio is not { } track || string.IsNullOrEmpty(Muxer)) throw new InvalidOperationException(I18n.Diagnostic("The separate media traces are missing.", "b1eb3d36e3a6"));
        return MediaMuxer.SaveTracks(Muxer, staging, async (video, audio, ct) =>
        {
            var first = await DownloadTrack(Address, UserAgent, video, 0, ct);
            await DownloadTrack(track.Address, track.UserAgent, audio, first, ct);
            return Engine.SanitizeFileName(Title + ".mkv");
        }, token);

        async Task<long> DownloadTrack(Uri address, string? agent, string path, long offset, CancellationToken cancellation)
        {
            using var idle = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
            idle.CancelAfter(TimeSpan.FromSeconds(35));
            using var request = new HttpRequestMessage(HttpMethod.Get, address);
            request.Options.Set(Transport.NoRedirect, true);
            if (agent is not null) request.Headers.TryAddWithoutValidation("User-Agent", agent);
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, idle.Token);
            if (response.StatusCode != System.Net.HttpStatusCode.OK ||
                response.Content.Headers.ContentType?.MediaType is "text/html" or "application/xhtml+xml" or "application/json")
                throw new IOException(I18n.Diagnostic("YouTube did not provide a complete media file.", "d0a6b97fa75e"));
            await using var input = await response.Content.ReadAsStreamAsync(idle.Token);
            await using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, FileOptions.Asynchronous);
            byte[] buffer = new byte[65536];
            while (true)
            {
                idle.CancelAfter(TimeSpan.FromSeconds(35));
                int bytes = await input.ReadAsync(buffer.AsMemory(0, pacer.ReadSize(buffer.Length)), idle.Token);
                idle.CancelAfter(Timeout.InfiniteTimeSpan);
                if (bytes == 0) break;
                await pacer.Pace(bytes, cancellation);
                await output.WriteAsync(buffer.AsMemory(0, bytes), cancellation);
                progress(offset + output.Position);
            }
            if (output.Length == 0 || response.Content.Headers.ContentLength is long length && output.Length != length)
                throw new IOException(I18n.Diagnostic("A YouTube media trail was incomplete.", "fb863fa6a221"));
            return output.Length;
        }
    }

    private static string? UserAgentFor(JsonElement data)
    {
        var userAgent = data.ValueKind == JsonValueKind.Object && data.TryGetProperty("http_headers", out var headers)
            ? Field(headers, "User-Agent") : "";
        return userAgent.Length is > 0 and <= 512 && !userAgent.Any(char.IsControl) ? userAgent : null;
    }

    private static bool HasCodec(JsonElement data, string field) => Field(data, field) is not ("" or "none");
    private static bool Flag(JsonElement data, string key) => data.ValueKind == JsonValueKind.Object &&
        data.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.True;
    private static string Field(JsonElement data, string key) => data.ValueKind == JsonValueKind.Object &&
        data.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString()! : "";
}
