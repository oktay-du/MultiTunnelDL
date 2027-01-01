using System.Numerics;
using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace MultiTunnelDL.Core;

internal static partial class Torrent
{
    private sealed record V2Piece(int Length, int LeafCount, byte[] Hash);
    private sealed record V2File(string Path, long Length, ReadOnlyMemory<byte> Root);
    private static readonly Comparer<string> Utf8Order = Comparer<string>.Create((left, right) =>
        Encoding.UTF8.GetBytes(left).AsSpan().SequenceCompareTo(Encoding.UTF8.GetBytes(right)));

    private static Meta ParseInfoV2(byte[] source, Bencode node, Bencode? layers, Uri[] trackers)
    {
        var info = node.Map;
        var name = SafeSegment(info.GetValueOrDefault("name")?.Text ?? "");
        int pieceSize = V2PieceSize(info);
        if (layers is null) throw new FormatException(I18n.Diagnostic("The metadata package does not contain a BitTorrent v2 tier of pieces.", "5d0589b3eb17"));
        int leavesPerPiece = pieceSize / Block;
        var emptyPiece = EmptyMerkleRoot(leavesPerPiece);
        var layerMap = layers.Map;
        var used = new HashSet<string>(StringComparer.Ordinal);
        List<FileEntry> files = [];
        List<V2Piece> pieces = [];
        long payload = 0;

        foreach (var file in V2Files(info)) AddFile(file);
        if (used.Count != layerMap.Count)
            throw new FormatException(I18n.Diagnostic("The BitTorrent v2 metadata packet contains unknown piece levels.", "f2c65ff60293"));
        bool multi = files.Count > 1 || files[0].Name.Contains(Path.DirectorySeparatorChar);
        var hash = SHA256.HashData(source.AsSpan(node.Start, node.End - node.Start));
        return new(name, files.ToArray(), payload, pieceSize, [], hash[..20], trackers, multi,
            info.GetValueOrDefault("private")?.Value is 1L, PiecesV2: pieces.ToArray(), FullHash: hash);

        void AddFile(V2File file)
        {
            var length = file.Length;
            int currentPiece = pieces.Count;
            files.Add(new(file.Path, length, (long)currentPiece * pieceSize));
            if (length == 0) return;
            payload = checked(payload + length);
            var root = file.Root;
            if (length <= pieceSize)
            {
                var leafCount = (uint)((length - 1) / Block + 1);
                pieces.Add(new((int)length, (int)BitOperations.RoundUpToPowerOf2(leafCount), root.ToArray()));
                return;
            }
            long count = (length - 1) / pieceSize + 1;
            var key = Convert.ToHexString(root.Span);
            if (count > MaxMetadata / 32 || pieces.Count + count > MaxMetadata / 32 ||
                !layerMap.TryGetValue(key, out var layer) || layer.Bytes.Length != count * 32)
                throw new FormatException(I18n.Diagnostic("The BitTorrent v2 piece level is the wrong length.", "89bec77a94fa"));
            used.Add(key);
            var hashes = layer.Bytes;
            var treeRoot = HashLayer(hashes.Span, emptyPiece);
            if (!CryptographicOperations.FixedTimeEquals(root.Span, treeRoot))
                throw new FormatException(I18n.Diagnostic("The BitTorrent v2 piece level does not match the file hash.", "6f303c0979e9"));
            for (int index = 0; index < count; index++)
            {
                var chunkLength = (int)Math.Min(pieceSize, length - (long)index * pieceSize);
                pieces.Add(new(chunkLength, leavesPerPiece, hashes.Slice(index * 32, 32).ToArray()));
            }
        }
    }

    private static int V2PieceSize(Dictionary<string, Bencode> info)
    {
        var size = info.GetValueOrDefault("piece length")?.Number ?? 0;
        if (size is < Block or > 8 * 1024 * 1024 || !BitOperations.IsPow2(size))
            throw new FormatException(I18n.Diagnostic("The BitTorrent v2 piece size is invalid.", "189e9430a24c"));
        return (int)size;
    }

    private static List<V2File> V2Files(Dictionary<string, Bencode> info)
    {
        if (info.GetValueOrDefault("file tree") is not { } tree || tree.Map.ContainsKey(""))
            throw new FormatException(I18n.Diagnostic("The BitTorrent v2 file tree is invalid.", "738f7ba7ec9d"));
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        List<V2File> files = [];
        Walk(tree.Map, "", 0);
        if (files.Count == 0) throw new FormatException(I18n.Diagnostic("The BitTorrent v2 file tree does not contain any files.", "5e5353ee2409"));
        return files;

        void Walk(Dictionary<string, Bencode> children, string parent, int depth)
        {
            if (depth > 25 || children.Count == 0) throw new FormatException(I18n.Diagnostic("Invalid depth or empty torrent v2 folder.", "1e36e3a9ff47"));
            foreach (var (key, value) in children.OrderBy(item => item.Key, Utf8Order))
            {
                var part = SafeSegment(key);
                var relative = parent.Length == 0 ? part : Path.Combine(parent, part);
                if (!names.Add(relative)) throw new FormatException(I18n.Diagnostic("Double Windows path in the torrent v2 file tree.", "6ff67f576458"));
                var entry = value.Map;
                if (!entry.TryGetValue("", out var properties)) { Walk(entry, relative, depth + 1); continue; }
                if (entry.Count != 1 || files.Count >= 2000) throw new FormatException(I18n.Diagnostic("Invalid BitTorrent v2 file entry.", "ece7ccdd3ad8"));
                var fields = properties.Map;
                var length = fields.GetValueOrDefault("length")?.Number ?? -1;
                var attributes = fields.GetValueOrDefault("attr")?.Text ?? "";
                var root = fields.GetValueOrDefault("pieces root")?.Bytes ?? default;
                if (length < 0 || attributes is not ("" or "x" or "h" or "hx" or "xh") || length > 0 && root.Length != 32)
                    throw new FormatException(I18n.Diagnostic("File size, attributes or SHA-256 file hash in the BitTorrent v2 file tree are invalid.", "6da34bac8a72"));
                files.Add(new(relative, length, root));
            }
        }
    }

    private static async Task<Bencode> FetchV2Layers(Peer peer, Dictionary<string, Bencode> info, CancellationToken token)
    {
        int size = V2PieceSize(info);
        int baseLayer = BitOperations.Log2((uint)(size / Block));
        Dictionary<string, Bencode> layers = new(StringComparer.Ordinal);
        int allocated = 0;
        foreach (var file in V2Files(info).Where(file => file.Length > size))
        {
            var name = Convert.ToHexString(file.Root.Span);
            if (layers.ContainsKey(name)) continue;
            var count = (file.Length - 1) / size + 1;
            if (count > MaxMetadata / 32 || allocated + count * 32 > MaxMetadata)
                throw new FormatException(I18n.Diagnostic("BitTorrent v2 tiers exceed the metadata limit.", "6f0fa031c371"));
            var result = new byte[(int)count * 32];
            allocated += result.Length;
            for (int offset = 0; offset < count; offset += 512)
            {
                var actual = Math.Min(512, (int)count - offset);
                var requested = (int)BitOperations.RoundUpToPowerOf2((uint)Math.Max(actual, 2));
                var packet = await peer.RequestHashes(file.Root, baseLayer, offset, requested, token);
                packet.AsSpan(0, actual * 32).CopyTo(result.AsSpan(offset * 32));
            }
            layers.Add(name, new Bencode((ReadOnlyMemory<byte>)result, 0, 0));
        }
        return new Bencode(layers, 0, 0);
    }

    private static bool MatchV2Piece(ReadOnlySpan<byte> content, V2Piece piece)
    {
        var leaves = new byte[piece.LeafCount * 32];
        for (int offset = 0, index = 0; offset < content.Length; offset += Block, index++)
            SHA256.HashData(content.Slice(offset, Math.Min(Block, content.Length - offset)), leaves.AsSpan(index * 32, 32));
        return CryptographicOperations.FixedTimeEquals(HashLayer(leaves, new byte[32]), piece.Hash);
    }

    private static byte[] EmptyMerkleRoot(int leaves)
    {
        Span<byte> children = stackalloc byte[64];
        children.Clear();
        for (int width = leaves; width > 1; width /= 2)
        {
            var parent = SHA256.HashData(children);
            parent.CopyTo(children);
            parent.CopyTo(children[32..]);
        }
        return children[..32].ToArray();
    }

    private static byte[] HashLayer(ReadOnlySpan<byte> hashes, ReadOnlySpan<byte> emptyNode)
    {
        int count = hashes.Length / 32;
        int width = (int)BitOperations.RoundUpToPowerOf2((uint)count);
        var tree = new byte[width * 32];
        hashes.CopyTo(tree);
        for (int index = count; index < width; index++) emptyNode.CopyTo(tree.AsSpan(index * 32, 32));
        while (width > 1)
        {
            width /= 2;
            for (int index = 0; index < width; index++)
            {
                // Child and parent buffers can overlap at the bottom of this array.
                var hash = SHA256.HashData(tree.AsSpan(index * 64, 64));
                hash.CopyTo(tree, index * 32);
            }
        }
        return tree[..32];
    }
}
