using System.Globalization;
using System.Net;

namespace MultiTunnelDL.Core;

internal sealed record FastTrackSource(string Hash, long? Size, string? Name, IPEndPoint[] Peers, string? Md5Tree = null)
{
    internal const int MaxPeers = 8;
    private const string Prefix = "fasttrack://";
    internal string DisplayName => Name ?? $"FastTrack-{Hash[..12]}.bin";
    internal string Key => FormattableString.Invariant($"fasttrack:{Hash}:{Size?.ToString(CultureInfo.InvariantCulture) ?? "unknown"}") +
        (Md5Tree is null ? "" : ":" + Md5Tree);
    internal string Link => $"{Prefix}file/{Hash}{Md5Tree}/{(Size?.ToString(CultureInfo.InvariantCulture) ?? "-")}" +
        (Name is null ? "" : "/" + Uri.EscapeDataString(Name)) +
        (Peers.Length == 0 ? "" : "?" + string.Join("&", Peers.Select(peer => "peer=" + Uri.EscapeDataString(peer.ToString()))));

    internal static bool IsLink(string link) => link.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase);

    internal static FastTrackSource Parse(string link)
    {
        if (FastTrackLink.IsPreviewLink(link))
        {
            var preview = FastTrackLink.Preview(link);
            return Create(preview.HashHex, preview.Size, preview.FileName, []);
        }
        if (link.Length > 4096 || link.Any(char.IsControl) ||
            !Uri.TryCreate(link, UriKind.Absolute, out var uri) || uri.Scheme != "fasttrack" ||
            uri.Host != "file" || uri.Port != -1 || uri.UserInfo.Length > 0 || uri.Fragment.Length > 0)
            throw new FormatException(I18n.Diagnostic("Specify a FastTrack link with file identifier.", "c377e96a9586"));
        string[] parts = uri.AbsolutePath.Split('/');
        if (parts.Length is not (3 or 4) || parts[0].Length != 0)
            throw new FormatException(I18n.Diagnostic("The FastTrack link contains invalid file data.", "1874bcf17930"));
        long? size = parts[2] == "-" ? null :
            long.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out long bytes) ? bytes :
            throw new FormatException(I18n.Diagnostic("The file size in the FastTrack link is invalid.", "499ef2199076"));
        string? name = parts.Length == 4 ? Uri.UnescapeDataString(parts[3]) : null;
        var peers = uri.Query.Length == 0 ? [] : uri.Query[1..].Split('&');
        if (peers.Length > MaxPeers || peers.Any(parameter => !parameter.StartsWith("peer=", StringComparison.Ordinal)))
            throw new FormatException(I18n.Diagnostic("The FastTrack link can contain up to eight TCP sources.", "9d33cbd1b7a1"));
        return Create(parts[1], size, name, peers.Select(parameter => Endpoint(Uri.UnescapeDataString(parameter[5..]))));
    }

    internal static FastTrackSource ForIdentity(string identity, long? size, string? name) => Create(identity, size, name, []);

    internal static string? LinkForPreview(string identity, long? size, string? name)
    {
        try { return ForIdentity(identity, size, name).Link; }
        catch (FormatException) { return null; }
    }

    internal static FastTrackSource ForHit(FastTrackPeerFile file) =>
        Create(file.Hash, file.Size, file.Name, file.Endpoint is string peer ? [Endpoint(peer)] : []);

    internal static IPEndPoint Endpoint(string address) =>
        IPEndPoint.TryParse(address, out var endpoint) && Gnutella.PublicPeer(endpoint.Address, endpoint.Port) ? endpoint :
            throw new FormatException(I18n.Diagnostic("Specify a public FastTrack IPv4 address with TCP port.", "6b4708d0c0fa"));

    internal FastTrackSource WithPeers(IEnumerable<IPEndPoint> peers) => this with { Peers = peers.Distinct().Take(MaxPeers).ToArray() };

    private static FastTrackSource Create(string identity, long? size, string? name, IEnumerable<IPEndPoint> peers)
    {
        if (identity.Length is not (40 or 72) || !identity.All(Uri.IsHexDigit) ||
            !identity.AsSpan(0, 40).ContainsAnyExcept('0') || size < 0 ||
            name is not null && (name.Length is < 1 or > 255 || !ArchiveExtraction.IsSafeFileName(name)))
            throw new FormatException(I18n.Diagnostic("The FastTrack link contains an invalid identifier, size or filename.", "a28fb07e857d"));
        string? md5Tree = identity.Length == 72 && identity.AsSpan(40).ContainsAnyExcept('0')
            ? identity[40..].ToLowerInvariant() : null;
        var endpoints = peers.Distinct().Take(MaxPeers).ToArray();
        if (endpoints.Length > 0 && size is null)
            throw new FormatException(I18n.Diagnostic("A FastTrack link with a direct TCP source needs a file size.", "97eac5a2b07b"));
        return new(identity[..40].ToLowerInvariant(), size, name, endpoints, md5Tree);
    }
}
