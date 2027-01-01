using System.Text.RegularExpressions;

namespace MultiTunnelDL.Core;

public sealed record CapturedLink(string Url, string Kind);

public static partial class CaptureLinks
{
    public static CapturedLink[] Read(string text) => LinkPattern().Matches(text[..Math.Min(text.Length, 65536)])
        .Select(match => Classify(match.Value.TrimEnd('.', ',', ';', ')', ']', '}')))
        .OfType<CapturedLink>().DistinctBy(link => link.Url, StringComparer.Ordinal).Take(50).ToArray();

    public static CapturedLink? Classify(string text)
    {
        if (FastTrackSource.IsLink(text) || FastTrackLink.IsPreviewLink(text))
        {
            try { return new(FastTrackSource.Parse(text).Link, "FastTrack"); }
            catch (FormatException) { return null; }
        }
        if (text.StartsWith("magnet:?", StringComparison.OrdinalIgnoreCase))
        {
            try { _ = Torrent.MagnetId(text); return new(text, "Magnet"); }
            catch (FormatException) { return null; }
        }
        if (!Uri.TryCreate(text, UriKind.Absolute, out var url) || url.Scheme is not ("http" or "https") ||
            url.UserInfo.Length != 0 || url.Host.Length == 0) return null;
        var host = url.IdnHost.ToLowerInvariant();
        var path = url.AbsolutePath;
        if (Usenet.IsNzbName(path)) return new(url.AbsoluteUri, "NZB");
        var extension = Path.GetExtension(path).ToLowerInvariant();
        var kind = extension switch
        {
            ".torrent" => "Torrent", ".m3u8" => "HLS", ".mpd" => "DASH",
            ".mp4" or ".webm" or ".mov" or ".mkv" or ".m4a" or ".mp3" or ".flac" or ".wav" => "Media",
            ".zip" or ".7z" or ".rar" or ".gz" or ".iso" or ".pdf" => "File",
            _ => ""
        };
        if (kind.Length > 0) return new(url.AbsoluteUri, kind);
        if (((host is "youtube.com" or "www.youtube.com" or "m.youtube.com") &&
            (path == "/watch" && url.Query.Contains("v=", StringComparison.Ordinal) || path.StartsWith("/shorts/", StringComparison.Ordinal))) ||
            (host == "youtu.be" && path.Length > 1)) return new(url.AbsoluteUri, "YouTube");
        bool hoster = host switch
        {
            "k2s.cc" or "keep2share.cc" or "k2share.cc" or "keep2s.cc" or "fboom.me" or "fileboom.me" or "tezfiles.com"
                => path.StartsWith("/file/", StringComparison.OrdinalIgnoreCase) && path.Length > 6,
            "1fichier.com" or "www.1fichier.com" => url.Query.Length > 1,
            "rapidgator.net" or "www.rapidgator.net" => path.StartsWith("/file/", StringComparison.OrdinalIgnoreCase) && path.Length > 6,
            "mediafire.com" or "www.mediafire.com" => path.StartsWith("/file/", StringComparison.OrdinalIgnoreCase) && path.Length > 6,
            _ => false
        };
        return hoster ? new(url.AbsoluteUri, "Hoster") : null;
    }

    [GeneratedRegex(@"(?:https?://|magnet:\?|fasttrack://)[^\s<>""'\x00-\x1F]+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex LinkPattern();
}
