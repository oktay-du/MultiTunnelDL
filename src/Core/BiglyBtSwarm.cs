using System.Security.Cryptography;
using System.Text;

namespace MultiTunnelDL.Core;

public sealed record BiglyBtSwarmSuggestion(string Title, string? Hash, string? Tracker, long? Bytes, int? Seeders,
    int? Leechers, string[] Networks, string[] Tags, string? Magnet)
{
    public string? I2pMagnet { get; init; }
    public int Reports { get; init; } = 1;
}

public sealed record BiglyBtSwarmSelection(string? Hash, string? Network, string? Title = null, string[]? Tags = null,
    string? ExpectedRevision = null, string? SourceReceiptId = null);
public sealed record BiglyBtSwarmBatchInput(BiglyBtSwarmSelection[]? Selections, string? ExpectedRevision = null);
public sealed record BiglyBtSwarmBatchPreview(BiglyBtSwarmPreview[] Items, string Revision);
public sealed record BiglyBtSwarmPreview(string Hash, string Network, string Title, string Magnet, string Kind, string[] Tags)
{
    public string? Revision { get; init; }
    public bool NeedsI2pDht { get; init; }
    public string? SourceReceiptId { get; init; }
    public BiglyBtSwarmDhtEvidence? DhtEvidence { get; init; }
}

public sealed record BiglyBtStoredSuggestionQuery(string? Id, int Offset = 0, int Limit = 25, string? SwarmNetwork = null);
public sealed record BiglyBtStoredSuggestion(BiglyBtSwarmSuggestion Suggestion, BiglyBtSwarmSelection[] Choices);
public sealed record BiglyBtStoredSuggestionPage(string ReceiptId, bool Available, int Offset, int Total,
    int? NextOffset, BiglyBtStoredSuggestion[] Items);

public sealed record BiglyBtSwarmDhtEvidence(string Network, string RouteId, string Route, DateTimeOffset ObservedAt);

public sealed record BiglyBtSwarmOrigin(string SourceReceiptId, string Network, string Revision)
{
    public BiglyBtSwarmDhtEvidence? DhtEvidence { get; init; }
}

public sealed class BiglyBtSwarmSourceException() : IOException(I18n.Diagnostic("The saved BiglyBT proposal does not contain this swarm version.", "3ea59098e5b2"));

public sealed class BiglyBtSwarmRevisionException() : IOException(I18n.Diagnostic("Swarm, net or metadata have been changed since the preview.", "513dab69fca8"));

internal static class BiglyBtSwarm
{
    private static readonly UTF8Encoding Utf8 = new(false, true);

    internal static byte[] AssociationKey(string infoHash)
    {
        string text = NormalizeHash(infoHash);
        return SHA1.HashData(Encoding.ASCII.GetBytes("az:rcm:assoc:" + text[..40].ToUpperInvariant()));
    }

    internal static BiglyBtSwarmPreview Preview(BiglyBtSwarmSelection selection)
    {
        string hash = NormalizeHash(selection.Hash);
        string network = selection.Network?.Trim().ToLowerInvariant() switch
        {
            "public" => "Public",
            "i2p" => "I2P",
            _ => throw new FormatException(I18n.Diagnostic("Select a public or I2P swarm for adoption.", "35ce74ecb8d4"))
        };
        string title = selection.Title?.Trim() is { Length: > 0 } supplied ? supplied : hash;
        if (title.Length > 160 || title.Any(char.IsControl))
            throw new FormatException(I18n.Diagnostic("The title of a swarm proposal shall not exceed 160 characters.", "f29ad22de078"));
        var tags = ContentCategories.NormalizeTags(selection.Tags ?? []);
        bool i2p = network == "I2P";
        string revision = Convert.ToHexStringLower(SHA256.HashData(System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(
            new { hash, network, title, tags })));
        if (selection.ExpectedRevision is not null && !revision.Equals(selection.ExpectedRevision, StringComparison.OrdinalIgnoreCase))
            throw new BiglyBtSwarmRevisionException();
        return new(hash, network, title, Magnet(hash, title, i2p), i2p ? Engine.I2pTorrentKind : "torrent", tags)
            { Revision = revision, NeedsI2pDht = i2p };
    }

    internal static BiglyBtSwarmSuggestion CopySuggestion(BiglyBtSwarmSuggestion suggestion) =>
        suggestion with { Networks = [.. suggestion.Networks], Tags = [.. suggestion.Tags] };

    internal static string[] RetainSuggestionRevisions(IEnumerable<BiglyBtSwarmSuggestion> suggestions) => suggestions
        .Where(suggestion => suggestion.Hash is not null)
        .SelectMany(suggestion => suggestion.Networks
            .Where(network => network is "Public" or "I2P")
            .Select(network => Preview(new(suggestion.Hash, network, suggestion.Title, suggestion.Tags)).Revision!))
        .Distinct(StringComparer.Ordinal).ToArray();

    internal static BiglyBtSwarmSuggestion[] Collect(IEnumerable<BiglyBtSwarmSuggestion> suggestions) =>
        suggestions.SelectMany(Variants)
            .GroupBy(item => (item.Hash, item.Tracker, Title: item.Hash is null ? item.Title : null, Network: item.Networks.SingleOrDefault()))
            .Select(group =>
            {
                var best = group.OrderByDescending(item => item.Seeders ?? -1).ThenByDescending(item => item.Tags.Length).First();
                string[] tags = group.SelectMany(item => item.Tags).Distinct(StringComparer.OrdinalIgnoreCase).Take(20).ToArray();
                return best with { Tags = tags, Reports = group.Sum(item => item.Reports) };
            })
            .OrderByDescending(item => item.Seeders ?? -1).ThenBy(item => item.Title, StringComparer.OrdinalIgnoreCase)
            .ThenBy(item => item.Networks.SingleOrDefault(), StringComparer.Ordinal).Take(50).ToArray();

    private static IEnumerable<BiglyBtSwarmSuggestion> Variants(BiglyBtSwarmSuggestion item)
    {
        if (item.Networks.Length == 0) { yield return item; yield break; }
        foreach (string network in item.Networks)
            yield return item with
            {
                Networks = [network],
                Magnet = network == "Public" ? item.Magnet : null,
                I2pMagnet = network == "I2P" ? item.I2pMagnet : null
            };
    }

    private static string NormalizeHash(string? text)
    {
        var hash = text?.Trim();
        if (hash is not { Length: 40 or 64 } || !hash.All(Uri.IsHexDigit) || hash.All(letter => letter == '0'))
            throw new FormatException(I18n.Diagnostic("Specify a torrent infohash with 40 or 64 hex characters.", "f6ecc0bfb5ee"));
        return hash.ToLowerInvariant();
    }

    private static string Magnet(string hash, string title, bool i2p) =>
        "magnet:?xt=" + (hash.Length == 40 ? "urn:btih:" : "urn:btmh:1220") + hash +
        "&dn=" + Uri.EscapeDataString(title) + (i2p ? "&net=I2P" : "");

    internal static BiglyBtSwarmSuggestion? Decode(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length is < 12 or > 512 || bytes[0] != (byte)'d') return null;
        try
        {
            var data = Bencode.Parse(bytes.ToArray(), maxNodes: 200).Map;
            string? title = Text("d", 160);
            if (title is null || data.GetValueOrDefault("r")?.Value is not long) return null;
            string? hash = data.GetValueOrDefault("h")?.Value is ReadOnlyMemory<byte> id &&
                id.Length is 20 or 32 && id.Span.ContainsAnyExcept((byte)0)
                ? Convert.ToHexStringLower(id.Span) : null;
            if (hash is null && data.ContainsKey("h")) return null;
            string? tracker = hash is null ? TrackerLabel(Text("t", 253)) : null;
            if (hash is null && tracker is null) return null;
            long bits = data.GetValueOrDefault("o") switch
            {
                null => 1,
                { Value: long mask } when mask is >= 0 and <= 7 => mask,
                _ => -1
            };
            if (bits < 0) return null;
            string[] networks = [.. new[] { (Bit: 1, Name: "Public"), (Bit: 2, Name: "I2P"), (Bit: 4, Name: "Tor") }
                .Where(item => (bits & item.Bit) != 0).Select(item => item.Name)];
            var tags = data.GetValueOrDefault("g")?.Value is ReadOnlyMemory<byte> raw ? Tags(raw.Span) : [];
            return new(title, hash, tracker, Number("s", long.MaxValue), (int?)Number("z", int.MaxValue),
                (int?)Number("l", int.MaxValue), networks, tags, (bits & 1) != 0 && hash is not null ? Magnet(hash, title, i2p: false) : null)
            {
                I2pMagnet = (bits & 2) != 0 && hash is not null ? Magnet(hash, title, i2p: true) : null
            };

            string? Text(string key, int limit)
            {
                if (data.GetValueOrDefault(key)?.Value is not ReadOnlyMemory<byte> value || value.Length > limit * 4) return null;
                string decoded = Utf8.GetString(value.Span).Trim();
                return decoded.Length is > 0 && decoded.Length <= limit && !decoded.Any(char.IsControl) ? decoded : null;
            }

            long? Number(string key, long maximum) => data.GetValueOrDefault(key)?.Value is long number &&
                number >= 0 && number <= maximum ? number : null;
        }
        catch (Exception error) when (error is FormatException or DecoderFallbackException) { return null; }
    }

    private static string? TrackerLabel(string? value)
    {
        if (value is null) return null;
        if (Uri.TryCreate(value, UriKind.Absolute, out var tracker) && tracker.Scheme is "http" or "https" or "udp")
            return tracker.IdnHost.Length > 0 ? tracker.IdnHost : null;
        return Uri.CheckHostName(value) != UriHostNameType.Unknown ? value : null;
    }

    private static string[] Tags(ReadOnlySpan<byte> bytes)
    {
        var tags = new List<string>();
        while (!bytes.IsEmpty && tags.Count < 20)
        {
            int count = bytes[0];
            bytes = bytes[1..];
            if (count > 40 || count > bytes.Length) break;
            string value = Utf8.GetString(bytes[..count]).Trim();
            bytes = bytes[count..];
            if (value.Length > 0 && !value.Contains(',') && !value.Any(char.IsControl)) tags.Add(value);
        }
        return [.. tags.Distinct(StringComparer.OrdinalIgnoreCase)];
    }
}
