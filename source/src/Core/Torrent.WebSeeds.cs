using System.Net;
using System.Net.Http.Headers;

namespace MultiTunnelDL.Core;

internal static partial class Torrent
{
    private static Uri[] ReadWebSeeds(Bencode? field, bool multi)
    {
        IEnumerable<Bencode> raw = field?.Value switch
        {
            List<Bencode> items => items,
            ReadOnlyMemory<byte> => [field],
            _ => []
        };
        return raw.Take(16).Where(value => value.Value is ReadOnlyMemory<byte>)
            .Select(value => Tracker(value.Text)).OfType<Uri>()
            .Where(seed => seed.Scheme is "http" or "https" && !Engine.IsOverlayHost(seed.IdnHost) &&
                seed.Fragment.Length == 0 && (!multi || seed.AbsolutePath.EndsWith('/')))
            .Distinct().Take(4).ToArray();
    }

    private static Uri[] ReadHttpSeeds(Bencode? field) => ReadWebSeeds(field, multi: false).Where(seed =>
        !seed.Query.TrimStart('?').Split('&').Any(parameter =>
            Uri.UnescapeDataString(parameter.Split('=', 2)[0]).ToLowerInvariant() is "info_hash" or "piece" or "ranges"))
        .ToArray();

    private sealed class WebSeedReader(HttpClient http, Meta metadata, HashSet<FileEntry> selected, DownloadPacer? pacer,
        bool readAhead = true, bool primary = true, Action<WebSeedFailure>? onFailure = null)
    {
        private readonly (Uri Address, bool Pieces)[] seeds =
            [.. (metadata.WebSeeds ?? []).Select(uri => (uri, false)), .. (metadata.HttpSeeds ?? []).Select(uri => (uri, true))];
        private readonly HashSet<(Uri, bool)> invalid = [];
        private SeedCache? cache;
        private sealed record SeedCache(Uri Uri, long Offset, byte[] Bytes);

        internal bool Available => seeds.Length > invalid.Count;

        internal async Task<(Uri Address, bool Pieces)?> ReadVerified(int piece, Memory<byte> destination, CancellationToken token)
        {
            var offset = (long)piece * metadata.PieceSize;
            var end = offset + destination.Length;
            foreach (var seed in seeds.Where(seed => !invalid.Contains(seed)))
            {
                destination.Span.Clear();
                try
                {
                    if (seed.Pieces)
                        await ReadHttpSeedPiece(http, seed.Address, metadata.InfoHash, piece, destination, pacer, token);
                    else foreach (var file in metadata.Files)
                    {
                        var start = file.Offset!.Value;
                        if (start >= end) break;
                        if (start + file.Size <= offset || file.Size == 0) continue;
                        var absolute = Math.Max(start, offset);
                        var count = (int)(Math.Min(start + file.Size, end) - absolute);
                        await ReadFileRange(Address(seed.Address, file), file, absolute - start,
                            destination.Slice((int)(absolute - offset), count), token);
                    }
                    if (VerifyPiece(metadata, piece, destination.Span)) return seed;
                    onFailure?.Invoke(new(seed.Address, primary, seed.Pieces, piece, true, destination.Length));
                    invalid.Add(seed);
                    cache = null;
                }
                catch (Exception error) when (!token.IsCancellationRequested && IsNetwork(error))
                {
                    cache = null;
                    onFailure?.Invoke(new(seed.Address, primary, seed.Pieces, piece, false));
                }
            }
            return null;
        }

        private Uri Address(Uri seed, FileEntry file)
        {
            if (!seed.AbsolutePath.EndsWith('/')) return seed;
            var builder = new UriBuilder(seed)
            {
                Path = seed.AbsolutePath + Uri.EscapeDataString(metadata.Name) +
                    (metadata.Multi ? "/" + string.Join('/', file.Name.Split(Path.DirectorySeparatorChar).Select(Uri.EscapeDataString)) : "")
            };
            return builder.Uri;
        }

        private async Task ReadFileRange(Uri address, FileEntry file, long offset, Memory<byte> destination, CancellationToken token)
        {
            if (cache is { } previous && previous.Uri == address && offset >= previous.Offset &&
                offset - previous.Offset + destination.Length <= previous.Bytes.Length)
            {
                previous.Bytes.AsMemory((int)(offset - previous.Offset), destination.Length).CopyTo(destination);
                return;
            }

            int desired = readAhead && selected.Contains(file) && pacer?.Active != true
                ? (int)Math.Min(file.Size - offset, Math.Max(destination.Length, 1024 * 1024)) : destination.Length;
            using var request = new HttpRequestMessage(HttpMethod.Get, address);
            request.Options.Set(Transport.NoRedirect, true);
            request.Headers.Range = new RangeHeaderValue(offset, offset + desired - 1);
            request.Headers.AcceptEncoding.ParseAdd("identity");
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
            limit.CancelAfter(TimeSpan.FromSeconds(20));
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, limit.Token);
            var range = response.Content.Headers.ContentRange;
            bool partial = response.StatusCode == HttpStatusCode.PartialContent && range?.Unit == "bytes" &&
                range.From == offset && range.To == offset + desired - 1 && range.Length == file.Size;
            bool full = response.StatusCode == HttpStatusCode.OK && offset == 0 && desired == file.Size;
            if (!(partial || full) || response.Content.Headers.ContentLength is long provided && provided != desired)
                throw new IOException(I18n.Diagnostic("The webseed has delivered an unexpected file range.", "abcad0777984"));
            await using var stream = await response.Content.ReadAsStreamAsync(limit.Token);
            var data = new byte[desired];
            await ReadSeedBody(stream, data, pacer, limit, token);
            if (data.Length > destination.Length) cache = new(address, offset, data);
            data.AsMemory(0, destination.Length).CopyTo(destination);
        }
    }

    internal static async Task ReadHttpSeedPiece(HttpClient http, Uri seed, byte[] hash, int piece, Memory<byte> destination,
        DownloadPacer? pacer, CancellationToken token)
    {
        string separator = seed.Query.Length == 0 ? "?" : "&";
        var target = new Uri(seed.AbsoluteUri + separator + FormattableString.Invariant($"info_hash={BinaryQuery(hash)}&piece={piece}"));
        using var request = new HttpRequestMessage(HttpMethod.Get, target);
        request.Options.Set(Transport.NoRedirect, true);
        request.Headers.AcceptEncoding.ParseAdd("identity");
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(TimeSpan.FromSeconds(20));
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, limit.Token);
        if (response.StatusCode != HttpStatusCode.OK || response.Content.Headers.ContentEncoding.Count != 0 ||
            response.Content.Headers.ContentType?.MediaType is "text/html" or "application/xhtml+xml" ||
            response.Content.Headers.ContentLength is long length && length != destination.Length)
            throw new IOException(I18n.Diagnostic("The HTTP seed does not provide a complete torrent piece.", "f2a39351e325"));
        await using var source = await response.Content.ReadAsStreamAsync(limit.Token);
        await ReadSeedBody(source, destination, pacer, limit, token);
        limit.CancelAfter(TimeSpan.FromSeconds(20));
        var extra = new byte[1];
        if (await source.ReadAsync(extra, limit.Token) != 0)
            throw new IOException(I18n.Diagnostic("The HTTP seed delivered more bytes than specified in the torrent.", "0fac4670f41d"));
    }

    private static async Task ReadSeedBody(Stream input, Memory<byte> destination, DownloadPacer? pacer,
        CancellationTokenSource limit, CancellationToken token, Action<int>? received = null)
    {
        for (int position = 0; position < destination.Length;)
        {
            int count = Math.Min(destination.Length - position, pacer?.ReadSize(32 * 1024) ?? 32 * 1024);
            if (pacer is not null)
            {
                limit.CancelAfter(Timeout.InfiniteTimeSpan);
                await pacer.Pace(count, token);
            }
            limit.CancelAfter(TimeSpan.FromSeconds(20));
            int read = 0;
            while (read < count)
            {
                int n = await input.ReadAsync(destination.Slice(position + read, count - read), limit.Token);
                if (n == 0) throw new EndOfStreamException();
                read += n;
                received?.Invoke(n);
            }
            limit.CancelAfter(Timeout.InfiniteTimeSpan);
            position += count;
        }
    }
}
