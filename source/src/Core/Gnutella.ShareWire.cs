using System.Buffers.Binary;
using System.Globalization;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace MultiTunnelDL.Core;

internal static partial class Gnutella
{
    private const byte PeerPing = 0x00, PeerPong = 0x01;
    internal sealed record SharedFile(uint Index, GnutellaShare File, string[] Words, string[] FoldedWords, string? TigerRoot = null);

    internal static SharedFile ShareEntry(uint index, GnutellaShare file, string? tigerRoot = null) =>
        new(index, file, ShareWords(file.Name, fold: false), ShareWords(file.Name, fold: true), tigerRoot);

    internal static byte[] ShareRoutingPatch(SharedFile[] shares)
    {
        var entries = new byte[RoutingSlots / 2];
        foreach (var file in shares)
        {
            foreach (var word in file.Words.Concat(file.FoldedWords).Distinct(StringComparer.Ordinal))
            {
                Set(word);
                for (int shorter = 1; shorter <= 3 && word.Length - shorter >= 3; shorter++)
                    Set(word[..^shorter]);
            }
            Set("urn:sha1:" + file.File.Sha1.ToLowerInvariant());
            if (file.TigerRoot is not null)
                Set($"urn:bitprint:{file.File.Sha1}.{file.TigerRoot}".ToLowerInvariant());
        }
        return entries;

        void Set(string word)
        {
            uint value = 0;
            for (int position = 0; position < word.Length; position++)
                value ^= (uint)(word[position] & 255) << ((position & 3) * 8);
            int slot = (int)(unchecked(value * 0x4f1bbcdcu) >> (32 - RoutingBits));
            // 4-bit delta of -6 turns the reset value of 7 into distance 1.
            entries[slot / 2] |= (byte)((slot & 1) == 0 ? 0xa0 : 0x0a);
        }
    }

    internal static SharedFile[] MatchShareQuery(ReadOnlySpan<byte> body, SharedFile[] shares)
    {
        if (body.Length is < 4 or > 8192) return [];
        var query = body[2..];
        int end = query.IndexOf((byte)0);
        if (end is < 0 or > 230) return [];
        var extensions = query[(end + 1)..];
        if (!extensions.IsEmpty && extensions[^1] == 0) extensions = extensions[..^1];
        string? sha1 = ReadUrn(extensions, out _, out string? tigerRoot);
        if (sha1 is not null)
            return shares.Where(file => file.File.Sha1 == sha1 &&
                (tigerRoot is null || file.TigerRoot == tigerRoot)).Take(8).ToArray();
        string[] words = ShareWords(Encoding.UTF8.GetString(query[..end]), fold: true);
        if (words.Length == 0 || HasExactShareQueryUrn(extensions)) return [];
        return shares.Where(file => words.All(word =>
            file.FoldedWords.Any(candidate => candidate == word ||
                word.Length >= 3 && candidate.StartsWith(word, StringComparison.Ordinal)))).Take(8).ToArray();
    }

    private static bool HasExactShareQueryUrn(ReadOnlySpan<byte> extensions)
    {
        while (!extensions.IsEmpty && extensions[0] != 0xc3)
        {
            int separator = extensions.IndexOf((byte)0x1c);
            string field = Encoding.ASCII.GetString(separator < 0 ? extensions : extensions[..separator]);
            if (field.StartsWith("urn:bitprint:", StringComparison.OrdinalIgnoreCase) ||
                field.StartsWith("urn:sha1:", StringComparison.OrdinalIgnoreCase) &&
                !field.Equals("urn:sha1:", StringComparison.OrdinalIgnoreCase)) return true;
            extensions = separator < 0 ? [] : extensions[(separator + 1)..];
        }
        return false;
    }

    private static string[] ShareWords(string text, bool fold)
    {
        text = text.ToLowerInvariant().Normalize(fold ? NormalizationForm.FormD : NormalizationForm.FormC);
        if (fold) text = new string([.. text.Where(character => char.GetUnicodeCategory(character) != UnicodeCategory.NonSpacingMark)]);
        return Regex.Matches(text, @"[\p{L}\p{Nd}]+").Select(match => match.Value)
            .Distinct(StringComparer.Ordinal).ToArray();
    }

    internal static byte[] ShareQueryHit(byte[] id, byte hops, IPEndPoint endpoint, byte[] clientId, SharedFile[] files, int uploadKiB)
    {
        if (id.Length != 16 || clientId.Length != 16 || files.Length is < 1 or > 8 || !PublicPeer(endpoint.Address, endpoint.Port))
            throw new ArgumentException(I18n.Diagnostic("Invalid information for a Gnutella hit.", "a348d32565e4"));
        using var payload = new MemoryStream();
        using var writer = new BinaryWriter(payload);
        writer.Write((byte)files.Length);
        writer.Write((ushort)endpoint.Port);
        writer.Write(endpoint.Address.GetAddressBytes());
        writer.Write((uint)Math.Min(uploadKiB * 8L, uint.MaxValue));
        Span<byte> size = stackalloc byte[8];
        foreach (var item in files)
        {
            writer.Write(item.Index);
            writer.Write((uint)Math.Min(item.File.Size, uint.MaxValue));
            writer.Write(Encoding.UTF8.GetBytes(item.File.Name));
            writer.Write((byte)0);
            writer.Write(Encoding.ASCII.GetBytes("urn:sha1:" + item.File.Sha1));
            if (item.TigerRoot is not null)
            {
                writer.Write((byte)0x1c);
                writer.Write(Encoding.ASCII.GetBytes($"urn:bitprint:{item.File.Sha1}.{item.TigerRoot}"));
            }
            if (item.File.Size >= uint.MaxValue)
            {
                BinaryPrimitives.WriteInt64LittleEndian(size, item.File.Size);
                int length = size.Length;
                while (size[length - 1] == 0) length--;
                byte[] encoded = EncodeShareCobs(size[..length]);
                writer.Write(new byte[] { 0x1c, 0xc3, 0xc2, (byte)'L', (byte)'F', (byte)(0x40 | encoded.Length) });
                writer.Write(encoded);
            }
            writer.Write((byte)0);
        }
        writer.Write("MTDL"u8);
        writer.Write(new byte[] { 2, 1, 0 });
        writer.Write(clientId);
        return Frame(id, QueryHit, (byte)Math.Min(hops + 1, 7), payload.ToArray());
    }

    private static byte[] EncodeShareCobs(ReadOnlySpan<byte> plain)
    {
        var output = new byte[plain.Length + 1];
        int codeAt = 0, position = 1;
        foreach (byte value in plain)
        {
            if (value != 0) output[position++] = value;
            else
            {
                output[codeAt] = (byte)(position - codeAt);
                codeAt = position++;
            }
        }
        output[codeAt] = (byte)(position - codeAt);
        return output;
    }

    internal static async Task PublishShares(Stream stream, IPEndPoint endpoint, byte[] clientId, SharedFile[] shares,
        byte[] routingPatch, int uploadKiB, Action connected, Action<int> hitsSent, CancellationToken token)
    {
        using (var setup = CancellationTokenSource.CreateLinkedTokenSource(token))
        {
            setup.CancelAfter(TimeSpan.FromSeconds(15));
            if (await ConnectLeaf(stream, setup.Token, routingPatch) == false)
                throw new IOException(I18n.Diagnostic("The configured counterpart is not a Gnutella ultrapeer.", "d17d78b5e616"));
        }
        connected();
        var header = new byte[HeaderSize];
        while (!token.IsCancellationRequested)
        {
            await stream.ReadExactlyAsync(header, token);
            uint length = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(19));
            if (length > 64 * 1024) throw new IOException(I18n.Diagnostic("Gnutella message exceeds the size limit.", "7ca6e9b3dae9"));
            var body = new byte[length];
            await stream.ReadExactlyAsync(body, token);
            if (header[16] == Bye) return;
            if (header[16] == PeerPing && length == 0 && header[18] <= 1)
            {
                var pong = new byte[14];
                BinaryPrimitives.WriteUInt16LittleEndian(pong, (ushort)endpoint.Port);
                endpoint.Address.GetAddressBytes().CopyTo(pong, 2);
                BinaryPrimitives.WriteUInt32LittleEndian(pong.AsSpan(6), (uint)shares.Length);
                ulong bytes = shares.Aggregate(0UL, (sum, file) => sum + Math.Min((ulong)file.File.Size, uint.MaxValue * 1024UL));
                BinaryPrimitives.WriteUInt32LittleEndian(pong.AsSpan(10), (uint)Math.Min(bytes / 1024, uint.MaxValue));
                await stream.WriteAsync(Frame(header[..16], PeerPong, (byte)(header[18] + 1), pong), token);
            }
            if (header[16] != Query || header[18] > 6) continue;
            var files = MatchShareQuery(body, shares);
            if (files.Length == 0) continue;
            await stream.WriteAsync(ShareQueryHit(header[..16], header[18], endpoint, clientId, files, uploadKiB), token);
            hitsSent(files.Length);
        }
    }
}
