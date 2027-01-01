using System.Buffers.Binary;
using System.Numerics;
using System.Security.Cryptography;

namespace MultiTunnelDL.Core;

internal static partial class Torrent
{
    private sealed class I2pSeedHashes
    {
        private readonly Meta meta;
        private readonly int pieceLayer;
        private readonly Dictionary<string, FileTree> roots = new(StringComparer.Ordinal);
        private readonly byte[][] empty;

        private sealed record FileTree(int Start, int Count, int Layer, byte[][] Upper)
        {
            internal int Height => Layer + Upper.Length - 1;
        }

        internal I2pSeedHashes(Meta meta, Dictionary<string, Bencode> info)
        {
            this.meta = meta;
            pieceLayer = BitOperations.Log2((uint)(meta.PieceSize / Block));
            empty = Enumerable.Range(0, pieceLayer + 1).Select(layer => EmptyMerkleRoot(1 << layer)).ToArray();
            var files = V2Files(info);
            for (int entry = 0; entry < files.Count; entry++)
            {
                var file = files[entry];
                if (file.Length == 0) continue;
                string root = Convert.ToHexString(file.Root.Span);
                if (roots.ContainsKey(root)) continue;
                int start = checked((int)(meta.Files[entry].Offset!.Value / meta.PieceSize));
                int count = checked((int)((file.Length - 1) / meta.PieceSize + 1));
                int baseLayer = count == 1 ? BitOperations.Log2((uint)meta.PiecesV2![start].LeafCount) : pieceLayer;
                int width = (int)BitOperations.RoundUpToPowerOf2((uint)count);
                var bottom = new byte[width * 32];
                for (int item = 0; item < width; item++)
                    (item < count ? meta.PiecesV2![start + item].Hash : empty[baseLayer]).CopyTo(bottom, item * 32);
                roots.Add(root, new(start, count, baseLayer, Levels(bottom)));
            }
        }

        internal async Task<byte[]> Reply(byte[] request, string path, FileRange[] files, CancellationToken token)
        {
            var rejected = (byte[])request.Clone();
            rejected[0] = 23;
            if (request.Length != 49 || !roots.TryGetValue(Convert.ToHexString(request.AsSpan(1, 32)), out var tree))
                return rejected;
            int layer = BinaryPrimitives.ReadInt32BigEndian(request.AsSpan(33));
            int index = BinaryPrimitives.ReadInt32BigEndian(request.AsSpan(37));
            int count = BinaryPrimitives.ReadInt32BigEndian(request.AsSpan(41));
            int proof = BinaryPrimitives.ReadInt32BigEndian(request.AsSpan(45));
            if (layer != 0 && layer != pieceLayer || layer >= tree.Height || count is < 2 or > 512 ||
                !BitOperations.IsPow2(count) || index < 0 || index % count != 0 ||
                index > (1L << (tree.Height - layer)) - count || proof < 0 || proof >= tree.Height - layer)
                return rejected;

            int subtreeHeight = BitOperations.Log2((uint)count);
            int siblings = Math.Max(0, proof - subtreeHeight + 1);
            byte[] result = new byte[49 + (count + siblings) * 32];
            request.CopyTo(result, 0);
            result[0] = 22;
            byte[]? chunk = null;
            byte[][]? leaves = null;
            int currentPiece = -1;
            for (int i = 0; i < count; i++) await Copy(layer, index + i, i);
            for (int i = 0; i < siblings; i++)
            {
                int level = subtreeHeight + i;
                await Copy(layer + level, (index >> level) ^ 1, count + i);
            }
            return result;

            async ValueTask Copy(int depth, int offset, int destination)
            {
                if (depth >= tree.Layer)
                {
                    tree.Upper[depth - tree.Layer].AsSpan(offset * 32, 32).CopyTo(result.AsSpan(49 + destination * 32));
                    return;
                }

                int width = 1 << (tree.Layer - depth);
                int piece = offset / width;
                if (piece >= tree.Count)
                {
                    empty[depth].CopyTo(result, 49 + destination * 32);
                    return;
                }
                if (currentPiece != piece)
                {
                    chunk ??= new byte[meta.PieceSize];
                    int amount = await ReadI2pSeedPiece(meta, path, files, tree.Start + piece, chunk, token);
                    var hashes = new byte[(1 << tree.Layer) * 32];
                    for (int start = 0; start < amount; start += Block)
                        SHA256.HashData(chunk.AsSpan(start, Math.Min(Block, amount - start)), hashes.AsSpan(start / Block * 32, 32));
                    leaves = Levels(hashes);
                    currentPiece = piece;
                }
                leaves![depth].AsSpan((offset % width) * 32, 32).CopyTo(result.AsSpan(49 + destination * 32));
            }
        }

        private static byte[][] Levels(byte[] bottom)
        {
            var levels = new byte[BitOperations.Log2((uint)(bottom.Length / 32)) + 1][];
            levels[0] = bottom;
            for (int depth = 1; depth < levels.Length; depth++)
            {
                var previous = levels[depth - 1];
                var next = levels[depth] = new byte[previous.Length / 2];
                for (int i = 0; i < next.Length; i += 32)
                    SHA256.HashData(previous.AsSpan(i * 2, 64), next.AsSpan(i, 32));
            }
            return levels;
        }
    }
}
