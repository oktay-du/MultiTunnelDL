using System.Globalization;
using System.Net;
using System.Security.Cryptography;

namespace MultiTunnelDL.Core;

internal static class I2pTorrentTracker
{
    private static readonly HashSet<string> AnnounceFields = new(StringComparer.OrdinalIgnoreCase)
    { "info_hash", "peer_id", "port", "uploaded", "downloaded", "left", "compact", "numwant", "ip", "event" };

    internal sealed class HttpFailure(int status, DateTimeOffset? retryAt)
        : IOException(FormattableString.Invariant($"{I18n.Diagnostic("The I2P tracker responded with HTTP", "15d55aa9372d")} {status}."))
    {
        internal int Status { get; } = status;
        internal DateTimeOffset? RetryAt { get; } = retryAt;
    }

    internal sealed record Peer(string Destination, string Label, string Discovery = "I2P-Tracker");
    internal sealed record Response(Peer[] Peers, int? Seeders, int? Leechers, string Detail, bool Accepted = true, TimeSpan? Interval = null);

    internal static Uri? DestinationUrl(string address)
    {
        int start = address.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ? 8 :
            address.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ? 7 : 0;
        if (start == 0 || address.Length < start + 516 || address.Any(char.IsControl)) return null;

        int end = address.IndexOfAny(['/', '?', '#'], start);
        if (end < 0) end = address.Length;
        string authority = address[start..end];
        int colon = authority.IndexOf(':');
        string name = colon < 0 ? authority : authority[..colon];
        if (name.EndsWith(".i2p", StringComparison.OrdinalIgnoreCase)) name = name[..^4];
        if (I2pSamSession.DestinationBytes(name) is not { } destination) return null;
        string suffix = colon < 0 ? "" : authority[colon..];
        string normalized = address[..start] + I2pSamSession.HashDestination(SHA256.HashData(destination)) + suffix + address[end..];
        return Uri.TryCreate(normalized, UriKind.Absolute, out var tracker) && Eligible(tracker) ? tracker : null;
    }

    internal static TimeSpan AnnounceInterval(TimeSpan? declared) => declared is { } interval
        ? (interval < TimeSpan.FromMinutes(1) ? TimeSpan.FromMinutes(1) : interval)
        : TimeSpan.FromMinutes(30);

    internal static bool RetryPending(DateTimeOffset? retry, DateTimeOffset now) => retry is { } at && at > now;

    internal static bool Eligible(Uri tracker) => tracker.Scheme is "http" or "https" &&
        tracker.UserInfo.Length == 0 && tracker.Fragment.Length == 0 && I2pSamSession.IsOverlayName(tracker.IdnHost);

    internal static async Task<Response> Announce(I2pSamSession session, Uri tracker, byte[] hash, byte[] peerId,
        long left, long downloaded, string announceEvent, CancellationToken token, long uploaded = 0, bool seed = false)
    {
        if (!Eligible(tracker)) throw new IOException(I18n.Diagnostic("I2P torrents require an HTTP(S) tracker address in the I2P network.", "2ec6862865ea"));
        Engine.CheckFilteredDomain(tracker.IdnHost);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(110));
        using var handler = new SocketsHttpHandler
        {
            UseProxy = false, AllowAutoRedirect = false, UseCookies = false, SslOptions = Transport.TlsOptions(),
            ConnectTimeout = TimeSpan.FromSeconds(82),
            ConnectCallback = (context, ct) =>
            {
                if (!context.DnsEndPoint.Host.Equals(tracker.IdnHost, StringComparison.OrdinalIgnoreCase) ||
                    context.DnsEndPoint.Port != tracker.Port)
                    throw new IOException(I18n.Diagnostic("The tracker retrieval has left the selected I2P address.", "156f15b4adb7"));
                return new(session.Connect(tracker.IdnHost, tracker.IsDefaultPort ? 0 : tracker.Port, ct));
            }
        };
        using var http = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
        return await Announce(http, tracker, session.LocalDestination, session.LocalHash, hash, peerId,
            left, downloaded, announceEvent, timeout.Token, uploaded, seed);
    }

    internal static async Task<Response> Announce(HttpClient http, Uri tracker, string localDestination, string localHash,
        byte[] hash, byte[] peerId, long left, long downloaded, string announceEvent, CancellationToken token,
        long uploaded = 0, bool seed = false)
    {
        var target = AnnounceUri(tracker, localDestination, hash, peerId, left, downloaded, announceEvent, uploaded, seed);
        using var request = new HttpRequestMessage(HttpMethod.Get, target)
        {
            Version = HttpVersion.Version11, VersionPolicy = HttpVersionPolicy.RequestVersionExact
        };
        request.Headers.UserAgent.ParseAdd("MultiTunnelDL");
        using var result = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
        if (!result.IsSuccessStatusCode)
        {
            var retryAt = Torrent.TrackerRetryAt(result.StatusCode, result.Headers.RetryAfter, DateTimeOffset.UtcNow);
            throw new HttpFailure((int)result.StatusCode, retryAt);
        }
        await using var content = await result.Content.ReadAsStreamAsync(token);
        var bytes = await Torrent.ReadBounded(content, 256 * 1024, token);
        if (announceEvent == "stopped" && bytes.Length == 0)
            return new([], null, null, "I2P Tracker has confirmed the end of the session.");
        return Parse(bytes, localHash);
    }

    internal static Uri AnnounceUri(Uri tracker, string localDestination, byte[] hash, byte[] id, long left, long downloaded, string phase, long uploaded = 0, bool seed = false)
    {
        if (!Eligible(tracker) || hash.Length != 20 || id.Length != 20 || left < 0 || downloaded < 0 || uploaded < 0 || phase is not ("started" or "completed" or "stopped" or ""))
            throw new FormatException(I18n.Diagnostic("Invalid parameters for the I2P tracker.", "8a86414094d1"));
        var query = string.Concat(tracker.GetComponents(UriComponents.Query, UriFormat.UriEscaped)
            .Split('&', StringSplitOptions.RemoveEmptyEntries).Where(parameter =>
            {
                var separator = parameter.IndexOf('=');
                var key = separator < 0 ? parameter : parameter[..separator];
                return !AnnounceFields.Contains(Uri.UnescapeDataString(key));
            }).Select(parameter => parameter + "&"));
        var target = new UriBuilder(tracker)
        {
            Query = query + "info_hash=" + Binary(hash) + "&peer_id=" + Binary(id) +
                FormattableString.Invariant($"&port=6881&uploaded={uploaded}&downloaded={downloaded}&left={left}&compact=1&numwant={(phase is "stopped" or "completed" || seed ? 0 : 40)}") +
                "&ip=" + Uri.EscapeDataString(localDestination + ".i2p") + (phase.Length == 0 ? "" : "&event=" + phase)
        };
        return target.Uri;

        static string Binary(byte[] value) => string.Concat(value.Select(item => FormattableString.Invariant($"%{item:X2}")));
    }

    internal static Response Parse(byte[] data, string localHash)
    {
        var dictionary = Bencode.Parse(data, maxNodes: 20_000).Map;
        if (dictionary.ContainsKey("failure reason"))
            return new([], null, null, "The I2P tracker has refused registration.", Accepted: false);
        var peers = new List<Peer>();
        var offered = dictionary.GetValueOrDefault("peers");
        if (offered?.Value is ReadOnlyMemory<byte> compact)
        {
            if (compact.Length % 32 != 0) throw new FormatException(I18n.Diagnostic("Invalid compact I2P peer list.", "d0e9743da8ef"));
            for (int offset = 0; offset < compact.Length && peers.Count < 80; offset += 32)
            {
                var address = compact.Span.Slice(offset, 32);
                if (address.ContainsAnyExcept((byte)0))
                {
                    string name = I2pSamSession.HashDestination(address);
                    peers.Add(new(name, name));
                }
            }
        }
        else if (offered?.Value is List<Bencode> list)
            foreach (var value in list.Take(160))
            {
                if (value.Value is not Dictionary<string, Bencode> record ||
                    record.GetValueOrDefault("ip")?.Value is not ReadOnlyMemory<byte> text || text.Length > 688) continue;
                string destination = record["ip"].Text;
                if (destination.EndsWith(".i2p", StringComparison.OrdinalIgnoreCase)) destination = destination[..^4];
                if (I2pSamSession.DestinationBytes(destination) is not { } decoded) continue;
                peers.Add(new(destination, I2pSamSession.HashDestination(SHA256.HashData(decoded))));
            }
        var result = peers.Where(peer => peer.Label != localHash).DistinctBy(peer => peer.Label).Take(80).ToArray();
        int interval = Math.Max(Count("interval") ?? 0, Count("min interval") ?? 0);
        return new(result, Count("complete"), Count("incomplete"), $"{result.Length} I2P peers reported by the tracker.",
            Interval: interval > 0 ? TimeSpan.FromSeconds(interval) : null);

        int? Count(string field) => dictionary.GetValueOrDefault(field)?.Value is long count && count is >= 0 and <= int.MaxValue
            ? (int)count : null;
    }
}
