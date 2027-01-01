using System.Buffers.Binary;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace MultiTunnelDL.Core;

public sealed record TorrentFileOption(int Index, string Path, long Length);
public sealed record TorrentFileList(string InfoHash, TorrentFileOption[] Files);
public sealed record TorrentFileSelection(string InfoHash, int[] Indices);
public sealed record TorrentPeerSources(bool Trackers, bool Dht, bool PeerExchange, bool Incoming);
[Flags]
public enum TorrentDiscoveryRoute { None = 0, HttpTracker = 1, UdpTracker = 2, Dht = 4, MetadataSource = 8, Empty = 16, WebSeed = 32 }

internal sealed record TorrentDiscoveryPolicy(bool Dht = true, bool Udp = true, Uri[]? AdditionalTrackers = null,
    Uri[]? CandidateTrackers = null, Action<Torrent.DhtNode>? ObserveDht = null, Torrent.DhtNode[]? DhtContacts = null,
    bool IncomingPeers = false, bool PeerExchange = false, bool Utp = false, bool Trackers = true)
{
    internal RangeDonor? Donor {get;init;}
    internal Torrent.DirectSource? Direct {get;init;}
    internal TorrentDiscoveryRoute AdditionalMethods => Trackers
        ? Torrent.TrackerMethods((AdditionalTrackers ?? []).Concat(CandidateTrackers ?? []).ToArray()) : TorrentDiscoveryRoute.None;

    internal TorrentDiscoveryPolicy Restrict(TorrentPeerSources? scope) => scope is null ? this : this with
    {
        Trackers = Trackers && scope.Trackers, Dht = Dht && scope.Dht, PeerExchange = PeerExchange && scope.PeerExchange,
        IncomingPeers = IncomingPeers && scope.Incoming
    };
}

internal static partial class Torrent
{
    public const int MaxMetadata = 4 * 1024 * 1024;
    private const int MaxMessage = 2 * 1024 * 1024;
    private const int Block = 16 * 1024;
    private sealed record FileEntry(string Name, long Size, long? Offset = null, bool Padding = false);
    private sealed record Meta(string Name, FileEntry[] Files, long Length, int PieceSize, byte[] Hashes,
        byte[] InfoHash, Uri[] Trackers, bool Multi, bool Private, DhtNode[]? Bootstrap = null,
        V2Piece[]? PiecesV2 = null, byte[]? FullHash = null, Uri[]? WebSeeds = null, Uri[]? HttpSeeds = null)
    {
        internal int PieceCount => PiecesV2?.Length ?? Hashes.Length / 20;
        internal string SelectionHash => Convert.ToHexString(FullHash ?? InfoHash);
        internal int InfoBytes { get; init; }
        internal int CheckedPieceLayers { get; init; }
        internal bool Hybrid { get; init; }
    }
    private sealed record Magnet(byte[] InfoHash, Uri[] Trackers, Uri? ExactSource)
    {
        internal bool V2 => InfoHash.Length == 32;
        internal byte[] WireHash => V2 ? InfoHash[..20] : InfoHash;
    }

    public static async Task<byte[]> ReadBounded(Stream stream, int maximum, CancellationToken token, string? sizeError = null)
    {
        using var result = new MemoryStream();
        var chunk = new byte[16384];
        int count;
        while ((count = await stream.ReadAsync(chunk, token)) > 0)
        {
            if (result.Length + count > maximum) throw new IOException(sizeError ?? I18n.Diagnostic("Torrent metadata exceeds the size limit.", "e69d0ef58dbf"));
            result.Write(chunk, 0, count);
        }
        return result.ToArray();
    }

    public static string Validate(byte[] bytes) => Metainfo(bytes).Name;
    internal static TorrentTrackerInspection InspectTrackers(byte[] bytes)
    {
        var meta = Metainfo(bytes);
        return new(meta.Name, meta.Private, meta.Trackers.Select(uri => meta.Private
            ? uri.GetLeftPart(UriPartial.Authority) : uri.AbsoluteUri).Distinct().ToArray(), 0);
    }
    internal static (string Name, long Length, TorrentFileList FileList) LocalMetadata(byte[] bytes, bool preferV2 = false)
    {
        var meta = Metainfo(bytes, preferV2);
        return (meta.Name, meta.Length, FileList(meta));
    }

    internal sealed record ProfileTorrent(string Name, long Length, TorrentFileList Files, Uri[] Trackers, bool Private);

    internal static ProfileTorrent InspectProfileMetainfo(byte[] bytes, bool preferV2)
    {
        var meta = Metainfo(bytes, preferV2);
        return new(meta.Name, meta.Length, FileList(meta), meta.Trackers, meta.Private);
    }

    private static TorrentFileList FileList(Meta meta) => new(meta.SelectionHash,
        meta.Files.Select((entry, index) => new TorrentFileOption(index, entry.Name, entry.Size)).ToArray());
    internal static TorrentDiscoveryRoute Discovery(byte[] bytes)
    {
        var meta = Metainfo(bytes);
        RequirePublicTrackers(meta.Trackers);
        var paths = meta.Private ? TorrentDiscoveryRoute.None : TorrentDiscoveryRoute.Dht;
        if (meta.WebSeeds is { Length: > 0 } || meta.HttpSeeds is { Length: > 0 }) paths |= TorrentDiscoveryRoute.WebSeed;
        return meta.Length == 0 ? TorrentDiscoveryRoute.Empty : Discovery(meta.Trackers, paths);
    }

    internal static bool RequiresUdp(TorrentDiscoveryRoute methods) =>
        (methods & (TorrentDiscoveryRoute.UdpTracker | TorrentDiscoveryRoute.Dht)) != 0 &&
        (methods & (TorrentDiscoveryRoute.HttpTracker | TorrentDiscoveryRoute.MetadataSource | TorrentDiscoveryRoute.WebSeed)) == 0;

    internal static TorrentDiscoveryRoute Discovery(string link)
    {
        if (!link.StartsWith("magnet:?", StringComparison.OrdinalIgnoreCase)) return TorrentDiscoveryRoute.MetadataSource;
        var magnet = ParseMagnet(link);
        var paths = magnet.ExactSource is null ? TorrentDiscoveryRoute.None : TorrentDiscoveryRoute.MetadataSource;
        if (magnet.Trackers.Length == 0 && magnet.ExactSource is null) paths |= TorrentDiscoveryRoute.Dht;
        return Discovery(magnet.Trackers, paths);
    }

    private static TorrentDiscoveryRoute Discovery(Uri[] trackers, TorrentDiscoveryRoute paths)
    {
        foreach (var tracker in trackers.Where(PublicTracker))
            paths |= tracker.Scheme == "udp" ? TorrentDiscoveryRoute.UdpTracker : TorrentDiscoveryRoute.HttpTracker;
        return paths;
    }

    internal static TorrentDiscoveryRoute TrackerMethods(Uri[] trackers) => Discovery(trackers, TorrentDiscoveryRoute.None);

    public static string MagnetId(string input) => Convert.ToHexString(ParseMagnet(input).InfoHash).ToLowerInvariant();
    internal static bool ContentMagnetAllowed(string input)
    {
        var magnet = ParseMagnet(input);
        return (magnet.ExactSource == null || magnet.ExactSource.Scheme == "https" && !Services.Local(magnet.ExactSource) &&
            !magnet.ExactSource.IsLoopback) && magnet.Trackers.All(t => !Services.Local(t) && !t.IsLoopback);
    }
    internal static bool PrefersV2(string link) =>
        link.StartsWith("magnet:", StringComparison.OrdinalIgnoreCase) && ParseMagnet(link, i2p: IsI2pMagnet(link)).V2;

    internal static string DisplayName(string link)
    {
        var value = link[8..].Split('&').FirstOrDefault(item => item.StartsWith("dn=", StringComparison.OrdinalIgnoreCase));
        return value is { Length: > 3 } ? Engine.SanitizeFileName(WebUtility.UrlDecode(value[3..])) : "Magnet-Link";
    }

    public static bool NeedsTrackerUdp(string link)
    {
        if (!link.StartsWith("magnet:?", StringComparison.OrdinalIgnoreCase)) return false;
        var magnet = ParseMagnet(link);
        return magnet.ExactSource is null && magnet.Trackers.All(tracker => tracker.Scheme == "udp");
    }

    internal static bool IsI2pMagnet(string input)
    {
        var parameters = MagnetParameters(input);
        return UseI2pNetwork(parameters["net"].ToArray(), parameters["tr"].Select(Tracker).OfType<Uri>().Distinct().ToArray());
    }

    internal static string I2pMagnetId(string input) => Convert.ToHexStringLower(ParseMagnet(input, i2p: true).InfoHash);

    private static ILookup<string, string> MagnetParameters(string input)
    {
        if (!input.StartsWith("magnet:?", StringComparison.OrdinalIgnoreCase) || input.Length > 16384)
            throw new FormatException(I18n.Diagnostic("Invalid Magnet Link.", "57a1ce78b4d3"));
        return input[8..].Split('&', StringSplitOptions.RemoveEmptyEntries).Select(item => item.Split('=', 2))
            .Where(item => item.Length == 2).ToLookup(item => item[0], item => Uri.UnescapeDataString(item[1]), StringComparer.OrdinalIgnoreCase);
    }

    private static bool UseI2pNetwork(string[] networks, Uri[] trackers) => !networks.Contains("Public", StringComparer.OrdinalIgnoreCase) &&
        (networks.Contains("I2P", StringComparer.OrdinalIgnoreCase) || networks.Length == 0 && trackers.Length > 0 &&
            trackers.All(tracker => Engine.IsI2p(tracker.IdnHost)));

    private static Magnet ParseMagnet(string input, bool i2p = false)
    {
        var parameters = MagnetParameters(input);
        const string prefix = "urn:btih:";
        var id = parameters["xt"].FirstOrDefault(term => term.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))?[prefix.Length..];
        var trackers = parameters["tr"].Select(Tracker).OfType<Uri>().Distinct().ToArray();
        var net = parameters["net"].ToArray();
        if (i2p)
        {
            if (!UseI2pNetwork(net, trackers)) throw new FormatException(I18n.Diagnostic("Specify a magnet link intended for I2P.", "ac9f93c52f01"));
            trackers = trackers.Where(I2pTorrentTracker.Eligible).ToArray();
            if (trackers.Length == 0 && !net.Contains("I2P", StringComparer.OrdinalIgnoreCase))
                throw new FormatException(I18n.Diagnostic("For a trackerless I2P magnet link, net=I2P is required.", "687342dec2bc"));
        }
        else if (net.Length > 0 && !net.Contains("Public", StringComparer.OrdinalIgnoreCase) ||
            trackers.Length > 0 && trackers.All(uri => Engine.IsOverlayHost(uri.IdnHost)))
            throw new FormatException(I18n.Diagnostic("This magnet link is intended for another network.", "56d1aefe136c"));
        if (!i2p) trackers = trackers.Where(PublicTracker).ToArray();
        var source = i2p ? null : parameters["xs"].Select(Tracker).OfType<Uri>()
            .FirstOrDefault(uri => uri.Scheme != "udp" && PublicTracker(uri));
        if (id is null)
        {
            const string v2Prefix = "urn:btmh:1220";
            var sha256 = parameters["xt"].FirstOrDefault(term => term.StartsWith(v2Prefix, StringComparison.OrdinalIgnoreCase))?[v2Prefix.Length..];
            if (sha256 is not { Length: 64 } || !sha256.All(Uri.IsHexDigit))
                throw new FormatException(I18n.Diagnostic("Magnet Link needs xt=urn:btih or a SHA-256 BitTorrent v2 hash.", "7e5d6215803a"));
            return new(Convert.FromHexString(sha256), trackers, source);
        }
        var hash = id.Length == 40 ? Convert.FromHexString(id) : Base32(id);
        return new(hash, trackers, source);
    }

    private static byte[] Base32(string text)
    {
        if (text.Length != 32) throw new FormatException(I18n.Diagnostic("Invalid BitTorrent infohash.", "9218931faba1"));
        byte[] result = new byte[20];
        const string alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";
        int value = 0, bits = 0, index = 0;
        foreach (var letter in text.ToUpperInvariant())
        {
            var digit = alphabet.IndexOf(letter);
            if (digit < 0) throw new FormatException(I18n.Diagnostic("Invalid BitTorrent infohash.", "9218931faba1"));
            value = (value << 5) | digit;
            bits += 5;
            if (bits < 8) continue;
            result[index++] = (byte)(value >> (bits - 8));
            bits -= 8;
        }
        return result;
    }

    private static Uri? Tracker(string raw)
    {
        if (I2pTorrentTracker.DestinationUrl(raw) is { } overlay) return overlay;
        if (Uri.TryCreate(raw, UriKind.Absolute, out var udp) && udp.Scheme == "udp" &&
            udp.HostNameType is UriHostNameType.Dns or UriHostNameType.IPv4 or UriHostNameType.IPv6 &&
            udp.Port is >= 1 and <= 65535 && udp.UserInfo.Length == 0 && udp.Fragment.Length == 0 &&
            !Engine.IsOnion(udp.IdnHost))
            return udp;
        try { return Engine.WebUrl(raw); }
        catch (FormatException) { return null; }
    }

    internal static Uri? EditableTracker(string raw) => Tracker(raw);

    private static Meta Metainfo(byte[] bytes, bool preferV2 = false)
    {
        var root = Bencode.Parse(bytes).Map;
        if (!root.TryGetValue("info", out var info)) throw new FormatException(I18n.Diagnostic("Torrent file does not contain any file information.", "e038bffb82e8"));
        List<Uri> trackers = [];
        if (root.GetValueOrDefault("announce") is Bencode tracker && Tracker(tracker.Text) is Uri primary) trackers.Add(primary);
        if (root.GetValueOrDefault("announce-list") is Bencode list)
            foreach (var tier in list.Items)
            foreach (var item in tier.Items)
                if (Tracker(item.Text) is Uri uri) trackers.Add(uri);
        var sources = trackers.Distinct().ToArray();
        var fields = info.Map;
        Meta parsed;
        if (fields.TryGetValue("meta version", out var version))
        {
            if (version.Number != 2) throw new FormatException(I18n.Diagnostic("This BitTorrent metadata version is not supported.", "86b83890c421"));
            var v2 = ParseInfoV2(bytes, info, root.GetValueOrDefault("piece layers"), sources);
            if (fields.ContainsKey("pieces"))
            {
                var legacy = ParseInfo(bytes, info, sources);
                if (!legacy.Files.Select(file => (file.Name, file.Size, file.Size == 0 ? null : file.Offset)).SequenceEqual(
                    v2.Files.Select(file => (file.Name, file.Size, file.Size == 0 ? null : file.Offset))))
                    throw new FormatException(I18n.Diagnostic("The file layouts of the hybrid torrent contradict each other.", "512c12ee16fa"));
                parsed = preferV2 ? v2 : legacy;
            }
            else parsed = v2;
        }
        else parsed = ParseInfo(bytes, info, sources);
        return parsed with
        {
            InfoBytes = info.End - info.Start,
            CheckedPieceLayers = fields.ContainsKey("meta version") ? root["piece layers"].Map.Count : 0,
            Hybrid = fields.ContainsKey("meta version") && fields.ContainsKey("pieces"),
            Bootstrap = ReadDhtBootstrap(root.GetValueOrDefault("nodes")),
            WebSeeds = ReadWebSeeds(root.GetValueOrDefault("url-list"), parsed.Multi),
            HttpSeeds = parsed.PiecesV2 is null ? ReadHttpSeeds(root.GetValueOrDefault("httpseeds")) : []
        };
    }

    private static Meta ParseInfo(byte[] bytes, Bencode node, Uri[] trackers)
    {
        var info = node.Map;
        if (info.TryGetValue("meta version", out var version) && version.Number != 2)
            throw new FormatException(I18n.Diagnostic("This BitTorrent metadata version is not supported.", "86b83890c421"));
        var name = SafeSegment((info.GetValueOrDefault("name.utf-8") ?? info.GetValueOrDefault("name"))?.Text ?? "");
        if (!info.TryGetValue("piece length", out var size) || size.Number is < Block or > 8 * 1024 * 1024 ||
            !info.TryGetValue("pieces", out var chunks))
            throw new FormatException(I18n.Diagnostic("BitTorrent v1 piece information is missing or piece size is not supported.", "73ac64c01964"));
        var files = info.GetValueOrDefault("files");
        FileEntry[] entries = files is null
            ? [new(name, info.GetValueOrDefault("length")?.Number ?? -1)]
            : files.Items.Select(item =>
            {
                var attributes = item.Map.GetValueOrDefault("attr")?.Text ?? "";
                if (attributes is not ("" or "p" or "x" or "h" or "hx" or "xh"))
                    throw new FormatException(I18n.Diagnostic("Torrent file attributes are not supported.", "68ebfbec5fbb"));
                var segments = (item.Map.GetValueOrDefault("path.utf-8") ?? item.Map.GetValueOrDefault("path"))?.Items ??
                    throw new FormatException(I18n.Diagnostic("Torrent file path is missing.", "ba183b1a0d8f"));
                if (segments.Count is 0 or > 25) throw new FormatException(I18n.Diagnostic("Invalid torrent directory depth.", "7219f3ebd702"));
                return new FileEntry(Path.Combine(segments.Select(segment => SafeSegment(segment.Text)).ToArray()),
                    item.Map.GetValueOrDefault("length")?.Number ?? -1, Padding: attributes == "p");
            }).ToArray();
        if (entries.Length is 0 or > 2000 || entries.Any(file => file.Size < 0) ||
            entries.Where(file => !file.Padding).Select(file => file.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() !=
                entries.Count(file => !file.Padding))
            throw new FormatException(I18n.Diagnostic("Torrent contains invalid file sizes or duplicate file paths.", "58b9ada9b81b"));
        long length = entries.Sum(file => file.Size);
        var hashes = chunks.Bytes.ToArray();
        if ((length == 0 ? 0 : (length - 1) / size.Number + 1) != hashes.Length / 20L || hashes.Length % 20 != 0)
            throw new FormatException(I18n.Diagnostic("Parts list does not match the torrent size.", "95cdea3357fc"));
        long offset = 0;
        List<FileEntry> actual = [];
        foreach (var entry in entries)
        {
            if (!entry.Padding) actual.Add(entry with { Offset = offset });
            offset += entry.Size;
        }
        if (actual.Count == 0) throw new FormatException(I18n.Diagnostic("The torrent does not contain any returnable files.", "b5a82e4689b8"));
        return new(name, actual.ToArray(), length, (int)size.Number, hashes, SHA1.HashData(bytes.AsSpan(node.Start, node.End - node.Start)),
            trackers, files is not null, info.GetValueOrDefault("private")?.Value is 1L);
    }

    private static string SafeSegment(string value)
    {
        if (value.Length is 0 or > 180 || value != value.Trim() || value.EndsWith('.') ||
            value.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
            Regex.IsMatch(value.Split('.')[0].TrimEnd(), @"^(CON|PRN|AUX|NUL|COM[0-9¹²³]|LPT[0-9¹²³])$", RegexOptions.IgnoreCase))
            throw new FormatException(I18n.Diagnostic("Torrent contains a filename that is invalid for Windows.", "9619a74769e9"));
        return value;
    }

    internal static async Task<(string Name, long Length, bool PeersAvailable, TorrentFileList FileList)> Inspect(
        Transport transport, string link, byte[]? local, CancellationToken token, TorrentDiscoveryPolicy? discovery = null,
        Action<Uri[]>? rememberTrackers = null, Action<Uri[]>? observeTrackers = null, bool preferV2 = false)
    {
        if (!transport.SupportsPeerTcp) throw new IOException(I18n.Diagnostic("BitTorrent is waiting for a TCP-enabled proxy connection.", "0a275463137f"));
        var id = RandomNumberGenerator.GetBytes(20);
        "-MT0100-"u8.CopyTo(id);
        var (meta, peers) = await Locate(transport, link, local, id, discovery ?? new(), token, rememberTrackers,
            metadataReady: observed => observeTrackers?.Invoke(observed.Trackers), preferV2: preferV2);
        return (meta.Name, meta.Length, meta.Length == 0 || peers.Count > 0, FileList(meta));
    }

    internal static async Task<byte[]> ContentMetainfo(Transport transport, string link, TorrentDiscoveryPolicy policy,
        bool preferV2, CancellationToken token)
    {
        if (!transport.SupportsPeerTcp) throw new IOException(I18n.Diagnostic("No protected TCP route available.", "3775b2a0738c"));
        var id = RandomNumberGenerator.GetBytes(20);
        "-MT0100-"u8.CopyTo(id);
        byte[]? result = null;
        await Locate(transport, link, null, id, policy, token, preferV2: preferV2,
            metainfoReceived: (file, allowed) => result = allowed ? file : null, metadataOnly: true).ConfigureAwait(false);
        return result ?? throw new IOException(I18n.Diagnostic("No full public metadata is received.", "e5311ebfa19d"));
    }

    private static async Task<(Meta Metadata, List<IPEndPoint> Peers)> Locate(
        Transport transport, string link, byte[]? local, byte[] id, TorrentDiscoveryPolicy policy, CancellationToken cancellation,
        Action<Uri[]>? rememberTrackers = null, Uri[]? trackerOverride = null, Action<Meta>? metadataReady = null,
        Action<byte[], bool>? metainfoReceived = null, Action<TrackerSample>? observeTracker = null, bool preferV2 = false,
        Action<TorrentMetainfoReceipt>? observeMetainfo = null, bool metadataOnly = false)
    {
        Meta metadata;
        List<IPEndPoint> peers;
        if (link.StartsWith("magnet:", StringComparison.OrdinalIgnoreCase))
        {
            var magnet = ParseMagnet(link);
            if (local is not null || magnet.ExactSource is not null)
            {
                string? source = null;
                var file = local ?? await Fetch(transport.Client, magnet.ExactSource!, MaxMetadata, cancellation,
                    uri => source = SourceLabel(uri));
                metadata = Metainfo(file, magnet.InfoHash.Length == 32);
                RequirePublicTrackers(metadata.Trackers);
                if (!(metadata.FullHash ?? metadata.InfoHash).AsSpan().SequenceEqual(magnet.InfoHash))
                    throw new IOException(I18n.Diagnostic("The torrent file does not match the magnet infohash.", "30e0e5cd86e6"));
                RecordMetainfo(observeMetainfo, metadata, local is null ? "http-exact-source" : "provided-metainfo", source, file, magnet);
                metainfoReceived?.Invoke(file, !metadata.Private && metadata.Length > 0);
                peers = metadataOnly ? [] : await Discover(metadata, magnet.Trackers);
            }
            else
            {
                // Without metadata, a tracker-bearing magnet might be private.
                peers = await FindPeers(transport, Filter(trackerOverride ?? magnet.Trackers), magnet.WireHash, id, 1, cancellation,
                    policy.Dht && magnet.Trackers.Length == 0, observeDht: policy.ObserveDht, dhtContacts: policy.DhtContacts,
                    observeTracker: observeTracker);
                metadata = await ReadMetadata(transport, peers, magnet, id, cancellation, metainfoReceived, policy.Utp,
                    observeMetainfo);
                metadataReady?.Invoke(metadata);
                if (policy.Trackers && !metadata.Private) rememberTrackers?.Invoke(metadata.Trackers.ToArray());
                if (!metadataOnly && !metadata.Private && trackerOverride is null && peers.Count < 8)
                    peers = peers.Concat(await FindPeers(transport, Fallback(magnet.Trackers), metadata.InfoHash, id, metadata.Length,
                        cancellation, allowDht: false, observeTracker: observeTracker)).Distinct().Take(80).ToList();
            }
        }
        else
        {
            string? source = null;
            var file = local ?? await Fetch(transport.Client, Engine.WebUrl(link), MaxMetadata, cancellation,
                uri => source = SourceLabel(uri));
            metadata = Metainfo(file, preferV2);
            RequirePublicTrackers(metadata.Trackers);
            RecordMetainfo(observeMetainfo, metadata, local is null ? "http-metainfo" : "provided-metainfo", source, file, null);
            metainfoReceived?.Invoke(file, !metadata.Private && metadata.Length > 0);
            peers = metadataOnly ? [] : await Discover(metadata, []);
        }
        return (metadata, peers);

        Uri[] Filter(IEnumerable<Uri> trackers) => !policy.Trackers ? [] :
            trackers.Where(uri => !Engine.IsOverlayHost(uri.IdnHost) && (uri.Scheme != "udp" || policy.Udp && transport.SupportsTrackerUdp))
                .Distinct().Take(16).ToArray();

        Uri[] Fallback(Uri[] original)
        {
            var known = Filter((policy.AdditionalTrackers ?? []).Except(original));
            var candidates = Filter((policy.CandidateTrackers ?? []).Except(original).Except(known)).Take(2).ToArray();
            return known.Take(8 - candidates.Length).Concat(candidates).ToArray();
        }

        async Task<List<IPEndPoint>> Discover(Meta meta, Uri[] magnetTrackers)
        {
            metadataReady?.Invoke(meta);
            if (policy.Trackers && !meta.Private) rememberTrackers?.Invoke(meta.Trackers.Concat(magnetTrackers).Distinct().ToArray());
            var trackers = Filter(trackerOverride ?? (meta.Private ? meta.Trackers : meta.Trackers.Concat(magnetTrackers)));
            var found = await FindPeers(transport, trackers, meta.InfoHash, id, meta.Length, cancellation, false, observeTracker: observeTracker);
            if (found.Count >= 8 || meta.Private || meta.Length == 0) return found;
            var fallback = trackerOverride is null ? Fallback(trackers) : [];
            var trackersTask = FindPeers(transport, fallback, meta.InfoHash, id, meta.Length, cancellation, false, observeTracker: observeTracker);
            if (!policy.Dht || !transport.SupportsTrackerUdp)
                return found.Concat(await trackersTask).Distinct().Take(80).ToList();
            var dhtTask = SearchDht(transport, meta.InfoHash, meta.Bootstrap, cancellation, policy.ObserveDht, policy.DhtContacts);
            await Task.WhenAll(trackersTask, dhtTask);
            return found.Concat(trackersTask.Result).Concat(dhtTask.Result).Distinct().Take(80).ToList();
        }
    }

    internal static Uri[] ValidateAdditionalTrackers(IEnumerable<string> entries)
    {
        var values = entries.Take(49).Select(raw => Tracker(raw.Trim())).ToArray();
        if (values.Length > 48 || values.Any(uri => uri is null || uri.UserInfo.Length != 0 || uri.Fragment.Length != 0 || Engine.IsOverlayHost(uri.IdnHost)))
            throw new FormatException(I18n.Diagnostic("Up to 48 tracker URLs with HTTP, HTTPS or UDP are allowed without login data.", "27eba0a72518"));
        return values.OfType<Uri>().Distinct().ToArray();
    }

    public static async Task<string> Save(Transport transport, string link, byte[]? local, string staging,
        Action<long, long> progress, CancellationToken cancellation, int peerLimit = 80, TorrentFileSelection? selection = null,
        DownloadPacer? pacer = null, TorrentDiscoveryPolicy? discovery = null, int requestWindow = 8,
        Action<Uri[]>? rememberTrackers = null, TrackerSession? trackerSession = null, Uri[]? trackerOverride = null,
        Action<Uri[]>? observeTrackers = null,
        Func<CancellationToken, Task<(Transport Transport, TorrentDiscoveryPolicy Policy)?>>? secondary = null,
        Action<bool, int>? pieceTransferred = null, Func<int>? parallelUploadLimit = null,
        Action<TorrentFileList>? discoveredFiles = null, Action<string, int, bool, string>? fileProgress = null,
        Action<byte[], bool>? metainfoReceived = null, Action<IPEndPoint, bool, PeerConnection>? peerConnection = null,
        DownloadPacer? uploadPacer = null, Observations? observations = null, bool preferV2 = false)
    {
        if (!transport.SupportsPeerTcp) throw new IOException(I18n.Diagnostic("BitTorrent is waiting for a TCP-enabled proxy connection.", "0a275463137f"));
        var id = RandomNumberGenerator.GetBytes(20);
        "-MT0100-"u8.CopyTo(id);
        var (metadata, peers) = await Locate(transport, link, local, id, discovery ?? new(), cancellation,
            rememberTrackers, trackerOverride, meta =>
            {
                if (discovery?.Trackers != false)
                {
                    trackerSession?.Attach(transport, meta.InfoHash, meta.Length, meta.Trackers, id, cancellation);
                    observeTrackers?.Invoke(meta.Trackers);
                }
                observations?.PiecesKnown(meta.PieceCount);
            }, metainfoReceived, observations?.Tracker, preferV2, observations?.Metainfo);
        var selected = SelectFiles(metadata, selection);
        discoveredFiles?.Invoke(FileList(metadata));
        long selectedLength = selected.Sum(file => file.Entry.Size);
        var mirrors = new WebSeedReader(transport.Client, metadata, selected.Select(file => file.Entry).ToHashSet(), pacer,
            onFailure: observations?.WebSeedFailed);
        if (selectedLength > 0 && !metadata.Private && (secondary is not null || discovery?.Direct!=null || discovery?.Donor!=null))
        {
            await SaveParallel(metadata, selected, transport, peers, secondary ?? (_=>Task.FromResult<(Transport,TorrentDiscoveryPolicy)?>(null)), discovery ?? new(),
                trackerOverride ?? metadata.Trackers, staging, progress, cancellation, pacer, peerLimit,
                requestWindow, trackerSession, id, pieceTransferred, selection is null ? parallelUploadLimit : null, fileProgress, peerConnection, uploadPacer,
                observations);
            return metadata.Name;
        }
        peers = peers.Take(peerLimit).ToList();
        var scarcity = new PieceAvailability(metadata.PieceCount);

        progress(0, selectedLength);
        var existing = PrepareTorrentOutput(metadata, staging, selected);
        await using var files = new TorrentFiles(staging, metadata.Multi, selected.Select(file => file.Entry).ToArray());
        byte[] buffer = new byte[metadata.PieceSize];
        var ranges = selected.Where(file => file.Entry.Size > 0).ToArray();
        int range = 0, index = NextPiece(0);
        int pieceCount = metadata.PieceCount;
        long total = 0;
        var failures = new Dictionary<IPEndPoint, int>();
        var announcedPeers = new HashSet<IPEndPoint>();
        var connectedAnnouncedPeers = new HashSet<IPEndPoint>();
        var exchange = discovery?.PeerExchange == true && !metadata.Private ? new PeerExchangeCandidates(peerLimit) : null;
        bool refreshedDht = false;
        while (index < pieceCount)
        {
            if (await ReuseStoredPieces()) break;
            AcceptAnnouncedPeers();
            if (exchange is not null)
                foreach (var candidate in exchange.Collect())
                    AddExchangedPeer(candidate);
            int previouslyAnnounced = announcedPeers.Count;
            var available = peers.Where(peer => failures.GetValueOrDefault(peer) < 2)
                .OrderByDescending(announcedPeers.Contains).ThenBy(peer => failures.GetValueOrDefault(peer)).Take(50).ToArray();
            if (available.Length == 0)
            {
                int length = PieceLength(index);
                if (await mirrors.ReadVerified(index, buffer.AsMemory(0, length), cancellation) is { } mirror)
                {
                    await CommitPiece(length, SourceLabel(mirror.Address), webSeed: mirror.Address, httpSeed: mirror.Pieces);
                    continue;
                }
                if (!refreshedDht && !metadata.Private && discovery is { Dht: true } && transport.SupportsTrackerUdp)
                {
                    refreshedDht = true;
                    var extra = await SearchDht(transport, metadata.InfoHash, metadata.Bootstrap, cancellation,
                        discovery.ObserveDht, discovery.DhtContacts);
                    var fresh = extra.Except(peers).Take(peerLimit).ToArray();
                    if (fresh.Length > 0)
                    {
                        peers = [.. fresh];
                        failures.Clear();
                        continue;
                    }
                }
                throw new IOException(I18n.Diagnostic("The route does not deliver valid torrent pieces via TCP peers or webseeds.", "0001a781ca28"));
            }
            foreach (var address in available)
            {
                var before = index;
                bool writing = false;
                try
                {
                    await using var peer = await Peer.Connect(transport, address, metadata.InfoHash, id, false, cancellation,
                        exchange, peerConnection is null ? null : info => peerConnection(address, true, info), discovery?.Utp == true);
                    using var supply = pacer?.Smart == true ? scarcity.Join() : null;
                    peer.Availability = supply;
                    if (announcedPeers.Contains(address) && connectedAnnouncedPeers.Add(address)) trackerSession?.ConnectedNewPeer();
                    await peer.Send([2], cancellation);
                    while (index < pieceCount)
                    {
                        if (await ReuseStoredPieces()) break;
                        if (peer.HasPiece(index) == false) break;
                        int length = PieceLength(index);
                        pacer?.Availability(scarcity.Sources(index));
                        await peer.Download(index, buffer.AsMemory(0, length), cancellation, pacer, requestWindow);
                        if (!VerifyPiece(metadata, index, buffer.AsSpan(0, length)))
                        {
                            observations?.PeerPieceRejected?.Invoke(new(index, true, length, address.ToString()));
                            throw new IOException(I18n.Diagnostic("The unit checksum is not correct.", "e296e91dbb2c"));
                        }
                        writing = true;
                        await CommitPiece(length, address.ToString());
                        if (announcedPeers.Contains(address)) trackerSession?.VerifiedNewPeerBytes(length);
                        AcceptAnnouncedPeers();
                        writing = false;
                    }
                }
                catch (Exception error) when (!writing && !cancellation.IsCancellationRequested && IsNetwork(error)) { }
                if (index > before) failures.Clear();
                failures[address] = failures.GetValueOrDefault(address) + 1;
                AcceptAnnouncedPeers();
                if (index == pieceCount || announcedPeers.Count != previouslyAnnounced) break;
            }
        }
        await files.Complete(cancellation);
        return metadata.Name;

        void AddExchangedPeer(IPEndPoint candidate)
        {
            if (!peers.Contains(candidate) && peers.Count < peerLimit * 3) peers.Add(candidate);
        }

        void AcceptAnnouncedPeers()
        {
            if (trackerSession is null) return;
            while (trackerSession.NewPeers.TryDequeue(out var announced))
            {
                if (peers.Count >= peerLimit * 2 || peers.Contains(announced)) continue;
                peers.Add(announced);
                announcedPeers.Add(announced);
                trackerSession.AcceptedNewPeer();
            }
        }

        int NextPiece(int next) => range == ranges.Length ? metadata.PieceCount :
            Math.Max(next, (int)(ranges[range].Start / metadata.PieceSize));

        int PieceLength(int piece) => metadata.PiecesV2?[piece].Length ??
            (int)Math.Min(buffer.Length, metadata.Length - (long)piece * metadata.PieceSize);

        async Task<bool> ReuseStoredPieces()
        {
            while (existing && index < pieceCount &&
                await TryReadResumePiece(metadata, staging, ranges, index, buffer, cancellation, observations?.LocalPieceRejected))
                await CommitPiece(PieceLength(index), LocalPieceSource, reuse: true);
            return index == pieceCount;
        }

        async Task CommitPiece(int length, string peer, bool reuse = false, Uri? webSeed = null, bool httpSeed = false)
        {
            long offset = (long)index * metadata.PieceSize;
            var end = offset + length;
            while (range < ranges.Length && ranges[range].Start < end)
            {
                var file = ranges[range];
                int startInPiece = (int)(Math.Max(file.Start, offset) - offset);
                int count = (int)(Math.Min(file.End, end) - offset - startInPiece);
                await files.Write(buffer.AsMemory(startInPiece, count), cancellation, reuse);
                fileProgress?.Invoke(file.Entry.Name, count, true, peer);
                total += count;
                if (file.End > end) break;
                range++;
            }
            observations?.Piece(new(index, length, true, peer, webSeed, httpSeed));
            index = NextPiece(index + 1);
            progress(total, selectedLength);
            if (!reuse) pieceTransferred?.Invoke(true, length);
        }
    }

    private static bool PrepareTorrentOutput(Meta meta, string staging, FileRange[] files)
    {
        bool existing = CheckPath(staging, allowMissing: true);
        if (!meta.Multi) return existing;
        Directory.CreateDirectory(staging);
        foreach (var file in files)
        {
            var path = Path.Combine(staging, file.Entry.Name);
            var directory = staging;
            foreach (var component in file.Entry.Name.Split(Path.DirectorySeparatorChar).SkipLast(1))
            {
                directory = Path.Combine(directory, component);
                if (!CheckPath(directory, allowMissing: true)) Directory.CreateDirectory(directory);
            }
            CheckPath(path, allowMissing: true);
        }
        return existing;
    }

    private static async Task<bool> TryReadResumePiece(Meta meta, string staging, FileRange[] files, int index,
        byte[] buffer, CancellationToken token, Action<LocalPieceFailure>? rejected)
    {
        try
        {
            await ReadStoredPiece(meta, staging, files, index, buffer, token, partial: true);
            return true;
        }
        catch (IOException error)
        {
            bool mismatch = error is StoredPieceHashException;
            int length = mismatch ? meta.PiecesV2?[index].Length ??
                (int)Math.Min(meta.PieceSize, meta.Length - (long)index * meta.PieceSize) : 0;
            rejected?.Invoke(new(index, mismatch, length));
            return false;
        }
    }

    private static bool VerifyPiece(Meta metadata, int index, ReadOnlySpan<byte> data) =>
        metadata.PiecesV2?[index] is { } v2 ? MatchV2Piece(data, v2) :
            SHA1.HashData(data).AsSpan().SequenceEqual(metadata.Hashes.AsSpan(index * 20, 20));

    private sealed record FileRange(FileEntry Entry, long Start)
    {
        public long End => Start + Entry.Size;
    }

    private static FileRange[] SelectFiles(Meta meta, TorrentFileSelection? selection)
    {
        var selected = selection?.Indices.ToHashSet();
        if (selection is not null && (!meta.SelectionHash.Equals(selection.InfoHash, StringComparison.Ordinal) ||
            selected!.Count == 0 || selected.Any(index => index < 0 || index >= meta.Files.Length)))
            throw new FormatException(I18n.Diagnostic("The file selection does not match the loaded torrent metadata.", "700cd1fc6038"));
        List<FileRange> files = [];
        for (int index = 0; index < meta.Files.Length; index++)
        {
            var entry = meta.Files[index];
            if (selected is null || selected.Contains(index)) files.Add(new(entry, entry.Offset!.Value));
        }
        return [.. files];
    }

    private static bool PublicTracker(Uri tracker) => !Engine.IsOverlayHost(tracker.IdnHost);

    private static bool HasPublicTrackersOrNone(Uri[] trackers) =>
        trackers.Length == 0 || trackers.Any(PublicTracker);

    private static void RequirePublicTrackers(Uri[] trackers)
    {
        if (!HasPublicTrackersOrNone(trackers))
            throw new FormatException(I18n.Diagnostic("This torrent file belongs to an overlay. Open I2P metadata through the I2P link collector.", "3972984c4edb"));
    }

    private static bool IsNetwork(Exception error) => error is IOException or System.Net.Sockets.SocketException or
        HttpRequestException or OperationCanceledException or FormatException or System.Security.Authentication.AuthenticationException;

    private static async Task<byte[]> Fetch(HttpClient http, Uri uri, int maximum, CancellationToken cancellation,
        Action<Uri>? observeOrigin = null)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        timeout.CancelAfter(TimeSpan.FromSeconds(18));
        using var response = await http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        response.EnsureSuccessStatusCode();
        observeOrigin?.Invoke(response.RequestMessage?.RequestUri ?? uri);
        await using var body = await response.Content.ReadAsStreamAsync(timeout.Token);
        return await ReadBounded(body, maximum, timeout.Token);
    }

    private static async Task<List<IPEndPoint>> FindPeers(Transport transport, Uri[] trackers, byte[] hash, byte[] id,
        long length, CancellationToken token, bool allowDht, DhtNode[]? bootstrap = null, Action<DhtNode>? observeDht = null,
        DhtNode[]? dhtContacts = null, Action<TrackerSample>? observeTracker = null, bool primary = true)
    {
        List<IPEndPoint> result = [];
        if (length == 0) return result;
        foreach (var tracker in trackers.Where(uri => uri.Scheme != "udp" || transport.SupportsTrackerUdp).Take(8))
        {
            await DiscoverTracker(transport, tracker, hash, id, length, result, token, observeTracker, primary);
            if (result.Count >= 40) break;
        }
        if (result.Count == 0 && allowDht && transport.SupportsTrackerUdp)
            return await SearchDht(transport, hash, bootstrap, token, observeDht, dhtContacts);
        return result.Distinct().Take(80).ToList();
    }

    private static void ParsePeers(ReadOnlySpan<byte> input, int size, List<IPEndPoint> output)
    {
        for (int offset = 0; offset + size + 2 <= input.Length && output.Count < 160; offset += size + 2)
        {
            var ip = new IPAddress(input.Slice(offset, size));
            int port = BinaryPrimitives.ReadUInt16BigEndian(input.Slice(offset + size, 2));
            if (port > 0) output.Add(new(ip, port));
        }
    }

    private static string BinaryQuery(byte[] buffer) => string.Concat(buffer.Select(value => $"%{value:X2}"));

    private sealed class MagnetMetadataUnavailable() :
        IOException(I18n.Diagnostic("The peers found did not provide matching magnetic metadata.", "ce50b57b676c"));

    private static Task<Meta> ReadMetadata(Transport transport, List<IPEndPoint> peers, Magnet magnet, byte[] id,
        CancellationToken token, Action<byte[], bool>? metainfoReceived, bool utp, Action<TorrentMetainfoReceipt>? observeMetainfo) =>
        ReadPeerMetadata(peers, magnet, (address, ct) => Peer.Connect(transport, address, magnet.WireHash, id, true, ct, utp: utp),
            TimeSpan.FromSeconds(15), token, metainfoReceived, "peer", address => address.ToString(), observeMetainfo);

    private static async Task<Meta> ReadPeerMetadata<TAddress>(IEnumerable<TAddress> peers, Magnet magnet,
        Func<TAddress, CancellationToken, Task<Peer>> connect, TimeSpan wait, CancellationToken token, Action<byte[], bool>? metainfoReceived,
        string sourceKind, Func<TAddress, string> sourceLabel, Action<TorrentMetainfoReceipt>? observeMetainfo, bool allowPrivate = true)
    {
        foreach (var address in peers.Take(12))
        {
            byte[] data;
            Meta accepted;
            Bencode? layers = null;
            bool hybrid;
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                timeout.CancelAfter(wait);
                await using var peer = await connect(address, timeout.Token);
                data = await peer.Metadata(timeout.Token);
                if (magnet.V2)
                {
                    if (!SHA256.HashData(data).AsSpan().SequenceEqual(magnet.InfoHash)) continue;
                    var info = Bencode.Parse(data);
                    if (info.Map.GetValueOrDefault("meta version")?.Number != 2) continue;
                    hybrid = info.Map.ContainsKey("pieces");
                    layers = await FetchV2Layers(peer, info.Map, timeout.Token);
                    accepted = ParseInfoV2(data, info, layers, magnet.Trackers);
                }
                else
                {
                    if (!SHA1.HashData(data).AsSpan().SequenceEqual(magnet.InfoHash)) continue;
                    var info = Bencode.Parse(data);
                    hybrid = info.Map.GetValueOrDefault("meta version")?.Number == 2;
                    accepted = ParseInfo(data, info, magnet.Trackers);
                }
            }
            catch (Exception error) when (!token.IsCancellationRequested && IsNetwork(error)) { continue; }
            token.ThrowIfCancellationRequested();
            if (!allowPrivate && accepted.Private)
                throw new IOException(I18n.Diagnostic("Private I2P torrents require an I2P tracker.", "46f31f4f43c0"));
            accepted = accepted with { InfoBytes = data.Length, CheckedPieceLayers = layers?.Map.Count ?? 0, Hybrid = hybrid };
            bool canWrap = (metainfoReceived is not null || observeMetainfo is not null) && (!hybrid || layers is not null);
            byte[]? file = canWrap ? WrapPeerMetainfo(data, accepted.Trackers, layers) : null;
            RecordMetainfo(observeMetainfo, accepted, sourceKind, sourceLabel(address), file, magnet);
            if (file is not null && file.Length <= MaxMetadata)
                metainfoReceived?.Invoke(file, !accepted.Private && accepted.Length > 0);
            return accepted;
        }
        throw new MagnetMetadataUnavailable();
    }

    internal static byte[] WrapPeerMetainfo(byte[] info, Uri[] trackers, Bencode? layers)
    {
        using var stream = new MemoryStream();
        stream.WriteByte((byte)'d');
        if (trackers is [var first, ..])
        {
            stream.Write("8:announce"u8);
            WriteBytes(Encoding.UTF8.GetBytes(first.AbsoluteUri));
            stream.Write("13:announce-listl"u8);
            foreach (var tracker in trackers)
            {
                stream.WriteByte((byte)'l');
                WriteBytes(Encoding.UTF8.GetBytes(tracker.AbsoluteUri));
                stream.WriteByte((byte)'e');
            }
            stream.WriteByte((byte)'e');
        }
        stream.Write("4:info"u8);
        stream.Write(info);
        if (layers is not null)
        {
            stream.Write("12:piece layersd"u8);
            foreach (var (root, pieceLayer) in layers.Map.OrderBy(entry => entry.Key, StringComparer.Ordinal))
            {
                WriteBytes(Convert.FromHexString(root));
                WriteBytes(pieceLayer.Bytes.Span);
            }
            stream.WriteByte((byte)'e');
        }
        stream.WriteByte((byte)'e');
        return stream.ToArray();

        void WriteBytes(ReadOnlySpan<byte> bytes)
        {
            stream.Write(Encoding.ASCII.GetBytes(FormattableString.Invariant($"{bytes.Length}:")));
            stream.Write(bytes);
        }
    }
    internal readonly record struct PeerConnection(string Id, bool Connected, bool Choked, bool ExtensionProtocol, bool PeerExchange, bool Utp, string? Discovery = null);

    internal sealed class Peer(Stream stream) : IAsyncDisposable
    {
        private readonly byte[] prefix = new byte[4];
        private byte[]? available;
        private readonly HashSet<int> announced = [];
        private bool choked = true;
        private PeerExchangeCandidates? peerExchange;
        private IPEndPoint? exchangeAddress;
        private PeerExchangeSession? exchangeSession;
        private I2pPeerExtensions? i2pExtensions;
        private I2pPeerExtensions? i2pConnection;
        private Action<PeerConnection>? observe;
        private PeerConnection connection;
        internal PieceAvailability.Session? Availability { get; set; }
        internal Func<byte[], CancellationToken, Task>? OnMessage { get; set; }

        public bool? HasPiece(int index) => announced.Contains(index) ? true : available is null ? null :
            index / 8 < available.Length && (available[index / 8] & (1 << (7 - (index % 8)))) != 0;

        public static async Task<Peer> Connect(Transport route, IPEndPoint endpoint, byte[] hash, byte[] id,
            bool extended, CancellationToken cancellation, PeerExchangeCandidates? exchange = null, Action<PeerConnection>? observe = null,
            bool utp = false)
        {
            bool tryUtp = utp && route.SupportsProtectedPeerUdp && Engine.IsPublicTrackerAddress(endpoint.Address);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
            timeout.CancelAfter(TimeSpan.FromSeconds(tryUtp ? 4 : 10));
            try
            {
                var stream = await route.OpenPeer(endpoint, timeout.Token);
                return await ExchangeHandshake(stream, endpoint, hash, id, extended, timeout.Token, exchange, observe);
            }
            catch (Exception error) when (tryUtp && !cancellation.IsCancellationRequested && IsNetwork(error))
            {
                using var fallback = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
                fallback.CancelAfter(TimeSpan.FromSeconds(9));
                var channel = await route.OpenProtectedPeerDatagrams(endpoint, fallback.Token);
                var stream = await UtpStream.Open(channel, fallback.Token);
                return await ExchangeHandshake(stream, endpoint, hash, id, extended, fallback.Token, exchange, observe);
            }
        }

        internal static async Task<Peer> ExchangeHandshake(Stream stream, IPEndPoint? endpoint, byte[] hash, byte[] id,
            bool extended, CancellationToken cancellation, PeerExchangeCandidates? exchange, Action<PeerConnection>? observe,
            I2pPeerExtensions? i2p = null)
        {
            try
            {
                var handshake = new byte[68];
                handshake[0] = 19;
                "BitTorrent protocol"u8.CopyTo(handshake.AsSpan(1));
                if (extended || exchange is not null || i2p is not null) handshake[25] = 0x10;
                hash.CopyTo(handshake, 28);
                id.CopyTo(handshake, 48);
                await stream.WriteAsync(handshake, cancellation);
                await stream.ReadExactlyAsync(handshake, cancellation);
                if (handshake[0] != 19 || !handshake.AsSpan(1, 19).SequenceEqual("BitTorrent protocol"u8) ||
                    !handshake.AsSpan(28, 20).SequenceEqual(hash) || extended && (handshake[25] & 0x10) == 0 ||
                    handshake.AsSpan(48, 20).SequenceEqual(id))
                    throw new IOException(I18n.Diagnostic("Peer has rejected the BitTorrent handshake.", "317ad3b8dd2f"));
                var peer = new Peer(stream);
                if (!extended && exchange is not null && endpoint is not null && (handshake[25] & 0x10) != 0)
                {
                    await peer.Send(PeerExchangeHandshake(), cancellation);
                    peer.exchangeSession = new(exchange, endpoint);
                }
                if (!extended && exchange is not null && endpoint is not null)
                {
                    peer.exchangeAddress = endpoint;
                    peer.peerExchange = exchange;
                    exchange.Add(endpoint);
                }
                if (i2p is not null && (handshake[25] & 0x10) != 0)
                {
                    await peer.Send(i2p.Handshake(), cancellation);
                }
                if (observe is not null)
                {
                    peer.observe = observe;
                    peer.Report(new(Convert.ToHexString(handshake.AsSpan(48, 20)), Connected: true, Choked: true,
                        ExtensionProtocol: (handshake[25] & 0x10) != 0, PeerExchange: false, Utp: stream is UtpStream));
                }
                peer.i2pExtensions = (handshake[25] & 0x10) != 0 ? i2p : null;
                i2p?.Connected();
                peer.i2pConnection = i2p;
                return peer;
            }
            catch { await stream.DisposeAsync(); throw; }
        }

        public async Task Send(byte[] payload, CancellationToken token)
        {
            if (stream is UtpStream)
            {
                var message = new byte[4 + payload.Length];
                BinaryPrimitives.WriteInt32BigEndian(message, payload.Length);
                payload.CopyTo(message, 4);
                await stream.WriteAsync(message, token);
                return;
            }
            BinaryPrimitives.WriteInt32BigEndian(prefix, payload.Length);
            await stream.WriteAsync(prefix, token);
            await stream.WriteAsync(payload, token);
        }

        private async Task<byte[]> Receive(CancellationToken token)
        {
            await stream.ReadExactlyAsync(prefix, token);
            int length = BinaryPrimitives.ReadInt32BigEndian(prefix);
            if (length is < 0 or > MaxMessage) throw new IOException(I18n.Diagnostic("Invalid torrent peer message.", "d11f55f78f24"));
            byte[] frame = new byte[length];
            await stream.ReadExactlyAsync(frame, token);
            if (length == 0) return frame;
            Availability?.Frame(frame);
            switch (frame[0])
            {
                case 0: choked = true; break;
                case 1: choked = false; break;
                case 4 when frame.Length == 5: announced.Add(BinaryPrimitives.ReadInt32BigEndian(frame.AsSpan(1))); break;
                case 5: available = frame[1..]; break;
            }
            if (exchangeSession is { } pex) await pex.Process(frame, payload => Send(payload, token));
            if (i2pExtensions is { } overlay) await overlay.Process(frame, payload => Send(payload, token));
            if (observe is not null) Report(connection with { Choked = choked, PeerExchange = exchangeSession?.Negotiated == true || i2pExtensions?.PexNegotiated == true });
            if (OnMessage is { } receive) await receive(frame, token);
            return frame;
        }

        private void Report(PeerConnection value)
        {
            if (value == connection) return;
            connection = value;
            observe?.Invoke(value);
        }

        public async Task Download(int index, Memory<byte> output, CancellationToken token, DownloadPacer? pacer, int requestWindow,
            TimeSpan? networkIdle = null, Action<int>? received = null)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            var deadline = networkIdle ?? TimeSpan.FromSeconds(35);
            timeout.CancelAfter(deadline);
            while (choked) await Receive(timeout.Token);
            timeout.CancelAfter(Timeout.InfiniteTimeSpan);
            if (HasPiece(index) == false) throw new IOException(I18n.Diagnostic("The peer does not have the desired piece.", "f062a653be2d"));
            byte[] request = new byte[13];
            request[0] = 6;
            BinaryPrimitives.WriteInt32BigEndian(request.AsSpan(1), index);
            int next = 0;
            int pending = 0;
            var requested = new bool[(output.Length + Block - 1) / Block];
            while (next < requested.Length || pending > 0)
            {
                int window = pacer?.Active == true ? 1 : Math.Clamp(requestWindow, 1, 32);
                while (next < requested.Length && pending < window)
                {
                    int start = next * Block;
                    int count = Math.Min(Block, output.Length - start);
                    if (pacer is not null) await pacer.Pace(count, token);
                    BinaryPrimitives.WriteInt32BigEndian(request.AsSpan(5), start);
                    BinaryPrimitives.WriteInt32BigEndian(request.AsSpan(9), count);
                    timeout.CancelAfter(deadline);
                    await Send(request, timeout.Token);
                    requested[next++] = true;
                    pending++;
                }
                var frame = await Receive(timeout.Token);
                if (choked) throw new IOException(I18n.Diagnostic("The peer has paused the transfer.", "9126812940ad"));
                if (frame.Length >= 13 && frame[0] == 16 && BinaryPrimitives.ReadInt32BigEndian(frame.AsSpan(1)) == index)
                    throw new IOException(I18n.Diagnostic("The peer has rejected the requested block.", "0c954e74e3c2"));
                if (frame.Length < 9 || frame[0] != 7) continue;
                int offset = BinaryPrimitives.ReadInt32BigEndian(frame.AsSpan(5));
                if (BinaryPrimitives.ReadInt32BigEndian(frame.AsSpan(1)) != index || offset < 0 || offset >= output.Length ||
                    offset % Block != 0 || !requested[offset / Block] || frame.Length - 9 != Math.Min(Block, output.Length - offset))
                    throw new IOException(I18n.Diagnostic("The peer has delivered an unsolicited torrent block.", "14b511c99d1d"));
                frame.AsMemory(9).CopyTo(output[offset..]);
                received?.Invoke(frame.Length - 9);
                requested[offset / Block] = false;
                pending--;
                timeout.CancelAfter(pending == 0 ? Timeout.InfiniteTimeSpan : deadline);
            }
        }

        internal async Task WaitForUnchoke(CancellationToken token, TimeSpan? networkIdle = null)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(networkIdle ?? TimeSpan.FromSeconds(35));
            while (choked) await Receive(timeout.Token);
        }

        public async Task<byte[]> Metadata(CancellationToken token)
        {
            await Send([20, 0, .. "d1:md11:ut_metadatai1eee"u8.ToArray()], token);
            int extension = 0, length = 0;
            while (extension == 0)
            {
                var message = await Receive(token);
                if (message.Length < 3 || message[0] != 20 || message[1] != 0) continue;
                var reply = Bencode.Parse(message[2..]).Map;
                var remote = reply.GetValueOrDefault("m")?.Map.GetValueOrDefault("ut_metadata")?.Number ?? 0;
                var size = reply.GetValueOrDefault("metadata_size")?.Number ?? 0;
                if (remote is < 1 or > 255 || size is < 1 or > MaxMetadata)
                    throw new IOException(I18n.Diagnostic("The peer does not provide valid magnetic metadata.", "453c7f39fa5f"));
                extension = (int)remote;
                length = (int)size;
            }
            byte[] metadata = new byte[length];
            for (int start = 0; start < length; start += Block)
            {
                int index = start / Block;
                int count = Math.Min(Block, length - start);
                await Send([20, (byte)extension, .. Encoding.ASCII.GetBytes($"d8:msg_typei0e5:piecei{index}ee")], token);
                while (true)
                {
                    var frame = await Receive(token);
                    if (frame.Length < 3 || frame[0] != 20 || frame[1] != 1) continue;
                    var reply = Bencode.Parse(frame[2..], allowTrailing: true);
                    if (reply.Map.GetValueOrDefault("piece")?.Number != index) continue;
                    if (reply.Map.GetValueOrDefault("msg_type")?.Number != 1 || frame.Length - reply.End - 2 != count)
                        throw new IOException(I18n.Diagnostic("Peer rejected the metadata block.", "4face9857b6d"));
                    frame.AsSpan(reply.End + 2, count).CopyTo(metadata.AsSpan(start));
                    break;
                }
            }
            return metadata;
        }

        public async Task<byte[]> RequestHashes(ReadOnlyMemory<byte> root, int baseLayer, int offset, int count, CancellationToken token)
        {
            byte[] request = new byte[49];
            request[0] = 21;
            root.CopyTo(request.AsMemory(1, 32));
            BinaryPrimitives.WriteInt32BigEndian(request.AsSpan(33), baseLayer);
            BinaryPrimitives.WriteInt32BigEndian(request.AsSpan(37), offset);
            BinaryPrimitives.WriteInt32BigEndian(request.AsSpan(41), count);
            // Integrity is checked against the metadata root after all batches arrive.
            await Send(request, token);
            while (true)
            {
                var response = await Receive(token);
                if (response.Length < request.Length || response[0] is not (22 or 23)) continue;
                if (!response.AsSpan(1, request.Length - 1).SequenceEqual(request.AsSpan(1))) continue;
                if (response[0] == 23 || response.Length != request.Length + count * 32)
                    throw new IOException(I18n.Diagnostic("The peer did not deliver the BitTorrent v2 piece level.", "3642ace2bcb4"));
                return response[request.Length..];
            }
        }

        public ValueTask DisposeAsync()
        {
            if (exchangeAddress is { } endpoint) peerExchange?.Remove(endpoint);
            exchangeAddress = null;
            i2pConnection?.Disconnected();
            i2pConnection = i2pExtensions = null;
            if (observe is not null)
            {
                Report(connection with { Connected = false });
                observe = null;
            }
            return stream.DisposeAsync();
        }
    }

    private sealed class TorrentFiles(string staging, bool multi, FileEntry[] entries) : IAsyncDisposable
    {
        private FileStream? active;
        private int index;
        private long left;

        private async Task Advance(CancellationToken token)
        {
            while (active is null && index < entries.Length)
            {
                token.ThrowIfCancellationRequested();
                var file = entries[index++];
                var path = multi ? Path.Combine(staging, file.Name) : staging;
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                active = new FileStream(path, FileMode.OpenOrCreate, FileAccess.Write, FileShare.Read, 1, FileOptions.Asynchronous);
                left = file.Size;
                if (left == 0) await FinishFile();
            }
        }

        public async Task Write(ReadOnlyMemory<byte> bytes, CancellationToken token, bool reuse)
        {
            while (bytes.Length != 0)
            {
                await Advance(token);
                var count = (int)Math.Min(bytes.Length, left);
                if (reuse) active!.Position += count;
                else await active!.WriteAsync(bytes[..count], token);
                bytes = bytes[count..];
                left -= count;
                if (left == 0) await FinishFile();
            }
        }

        private async Task FinishFile()
        {
            active!.SetLength(active.Position);
            await active.DisposeAsync();
            active = null;
        }

        public Task Complete(CancellationToken token) => Advance(token);
        public ValueTask DisposeAsync() => active?.DisposeAsync() ?? ValueTask.CompletedTask;
    }
}
