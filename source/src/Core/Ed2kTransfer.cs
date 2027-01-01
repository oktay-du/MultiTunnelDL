using System.Buffers.Binary;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Security.Cryptography;

namespace MultiTunnelDL.Core;

internal static partial class Ed2kTransfer
{
    private const byte Protocol = 0xe3;
    private const byte Hello = 0x01, HelloAnswer = 0x4c, SelectFile = 0x4f, NoFile = 0x48, StartUpload = 0x54,
        AcceptUpload = 0x55, OutOfParts = 0x57, RequestParts = 0x47, SendingPart = 0x46;
    private const int MaxBlock = 184320;

    internal static IPEndPoint[] Sources(string link)
    {
        var endpoints = link.Split('|').Skip(5)
            .Where(field => field.StartsWith("sources,", StringComparison.OrdinalIgnoreCase))
            .SelectMany(field => field[8..].Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
            .Select(source => IPEndPoint.TryParse(source, out var endpoint) ? endpoint : null).OfType<IPEndPoint>()
            .Where(endpoint => endpoint.AddressFamily == AddressFamily.InterNetwork && endpoint.Port != 0 &&
                Engine.IsPublicTrackerAddress(endpoint.Address)).Distinct().Take(16).ToArray();
        return endpoints;
    }

    internal static string Key(Ed2kFileLink file) =>
        "ed2k:" + file.Digest + ":" + file.Size.ToString(CultureInfo.InvariantCulture);

    internal sealed record TransferSources(Ed2kFileLink File, IPEndPoint[] Peers, Uri[] Mirrors, byte[][] Hashes);

    internal static TransferSources ReadSources(string link)
    {
        var file = Ed2kFile.Parse(link);
        if (file.Size is < 1 or > uint.MaxValue)
            throw new FormatException(I18n.Diagnostic("Direct eD2k supports file sizes from 1 byte to just under 4 GiB.", "aafd8c8168ea"));
        var sources = Sources(link);
        var mirrors = link.Split('|').Skip(5).Where(field => field.StartsWith("s=", StringComparison.OrdinalIgnoreCase))
            .Select(field => field[2..]).Select(field => field.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
                ? field : Uri.UnescapeDataString(field))
            .Select(field => Uri.TryCreate(field, UriKind.Absolute, out var uri) && Engine.IsPublicHttpsAddress(uri) &&
                uri.Fragment.Length == 0 ? uri : null).OfType<Uri>().Distinct().Take(8).ToArray();
        return new(file, sources, mirrors, PartHashes(link, file));
    }

    internal static bool CanResume(string link, string staging, string? storedHashset = null)
    {
        if (!File.Exists(staging) || new FileInfo(staging).Length < Ed2kFile.PartSize) return false;
        try
        {
            var file = Ed2kFile.Parse(link);
            return PartHashes(link, file).Length > 0 || ReadSavedHashes(storedHashset, file).Length > 0;
        }
        catch (FormatException) { return false; }
    }

    private static byte[][] PartHashes(string link, Ed2kFileLink file)
    {
        var options = link.Split('|').Skip(5).Where(field => field.StartsWith("p=", StringComparison.OrdinalIgnoreCase)).Take(2).ToArray();
        if (options.Length == 0) return [];
        if (options.Length != 1 || file.Size is < 1 or > uint.MaxValue)
            throw new FormatException(I18n.Diagnostic("The eD2k link contains an invalid part hash set.", "90b504c425bf"));
        return ParseHashes(options[0][2..], file);
    }

    private const string SavedHashsetPrefix = "ed2k-parts:";

    private static byte[][] ReadSavedHashes(string? stored, Ed2kFileLink file)
    {
        if (stored is null || !stored.StartsWith(SavedHashsetPrefix, StringComparison.Ordinal) || stored.Length > 16384) return [];
        try { return ParseHashes(stored[SavedHashsetPrefix.Length..], file); }
        catch (FormatException) { return []; }
    }

    private static byte[][] ParseHashes(string encoded, Ed2kFileLink file)
    {
        var entries = encoded.Split(':');
        int count = (int)((file.Size + Ed2kFile.PartSize - 1) / Ed2kFile.PartSize);
        bool aligned = file.Size % Ed2kFile.PartSize == 0;
        if (entries.Any(entry => entry.Length != 32 || !entry.All(char.IsAsciiHexDigit)) ||
            !(entries.Length == count || aligned && entries.Length == count + 1))
            throw new FormatException(I18n.Diagnostic("The eD2k part hashset does not match the file size.", "ffa2a9b03704"));
        var hashes = entries.Select(Convert.FromHexString).ToArray();
        return AuthenticateHashes(hashes, file, count, aligned);
    }

    private static byte[][] AuthenticateHashes(byte[][] hashes, Ed2kFileLink file, int count, bool aligned)
    {
        var final = Convert.FromHexString(file.Digest);
        var empty = new Md4().Finish();
        if (hashes.Length > count && !hashes[^1].AsSpan().SequenceEqual(empty))
            throw new FormatException(I18n.Diagnostic("The final eD2k part hash is invalid.", "2873607a2823"));
        var root = new Md4();
        foreach (var hash in hashes.Take(count)) root.Append(hash);
        bool match = count == 1 ? hashes[0].AsSpan().SequenceEqual(final) : root.Finish().AsSpan().SequenceEqual(final);
        if (!match && aligned)
        {
            var withEmpty = new Md4();
            foreach (var hash in hashes.Take(count)) withEmpty.Append(hash);
            withEmpty.Append(empty);
            match = withEmpty.Finish().AsSpan().SequenceEqual(final);
        }
        if (!match) throw new FormatException(I18n.Diagnostic("The eD2k part hash set does not match the file hash.", "2100e2a5acc2"));
        return hashes[..count];
    }

    internal static async Task<string> Save(Func<IPEndPoint, CancellationToken, Task<Stream>> dial, string link, string staging,
        Action<long, long?> progress, DownloadPacer? pacer, CancellationToken token, HttpClient? web = null,
        Func<Ed2kFileLink, CancellationToken, Task<IPEndPoint[]>>? discover = null, Ed2kTransferObservations? observations = null,
        Func<Ed2kFileLink, CancellationToken, Task<Ed2kDiscovery.FoundPeer[]>>? discoverWithOrigin = null,
        string? storedHashset = null, Action<string>? recordHashset = null, RangeDonor? donor = null)
    {
        var (file, sources, mirrors, partHashes) = ReadSources(link);
        string? hashsetSource = partHashes.Length > 0 ? "link" : null;
        if (partHashes.Length == 0)
        {
            partHashes = ReadSavedHashes(storedHashset, file);
            if (partHashes.Length > 0) hashsetSource = "stored";
        }
        observations?.Initialize(file.Size, hashsetSource);
        var digest = Convert.FromHexString(file.Digest);
        var user = RandomNumberGenerator.GetBytes(16);
        Exception? problem = null;
        if (File.Exists(staging) && (File.GetAttributes(staging) & FileAttributes.ReparsePoint) != 0)
            throw new IOException(I18n.Diagnostic("The eD2k subfile shall not be a symbolic link.", "8760ef2cec03"));
        await using var output = new FileStream(staging, FileMode.OpenOrCreate,
            FileAccess.ReadWrite, FileShare.None, 65536, FileOptions.Asynchronous);
        long existing = output.Length;
        var (verified, resumeOutcome) = partHashes.Length > 0 ? await ValidPrefix(output, partHashes, file.Size, token) : (0U, "no-hashset");
        if (existing > 0) observations?.ReportResume(new(existing, verified, existing - verified, resumeOutcome));
        output.SetLength(verified);
        if(donor!=null && donor.Size==file.Size && partHashes.Length!=0)
            verified=checked((uint)await donor.Ed2k(output,verified,partHashes,token));
        observations?.VerifiedThrough(verified, null, "Sub-checksum");
        long writtenThrough = verified, ignoredMirrorPrefix = 0;
        var links = sources.Select(peer => (Peer: peer, Source: new Ed2kTransferObservations.Source("Direct link", peer.ToString()))).ToArray();
        var webMirrors = web is null ? [] : mirrors.Select((uri, index) =>
            (Uri: uri, Source: new Ed2kTransferObservations.Source("HTTPS mirror", $"{uri.Authority} · #{index + 1}"))).ToArray();
        foreach (var (_, source) in links) observations?.Register(source);
        foreach (var (_, source) in webMirrors) observations?.Register(source);
        try
        {
            if (verified == file.Size)
            {
                output.SetLength(verified);
                progress(verified, file.Size);
                return await VerifyFinal(null);
            }
            await foreach (var (source, receive) in Candidates())
            {
                token.ThrowIfCancellationRequested();
                output.SetLength(verified);
                output.Position = verified;
                long requestedOffset = verified;
                writtenThrough = verified;
                ignoredMirrorPrefix = 0;
                progress(verified, file.Size);
                try
                {
                    observations?.Report(source, "Connected");
                    await receive();
                    var name = await VerifyFinal(source);
                    observations?.Report(source, "Tested");
                    RecordAttempt("verified", file.Size);
                    return name;
                }
                catch (Exception error) when (!token.IsCancellationRequested && error is PeerException or SocketException or OperationCanceledException)
                {
                    observations?.RetainPrefix(verified);
                    observations?.Report(source, error is OperationCanceledException ? "Timeout" : "Failure of retrieval or verification");
                    RecordAttempt(error is OperationCanceledException ? "timed-out" : "rejected", verified);
                    problem = error;
                }
                catch
                {
                    observations?.Report(source, token.IsCancellationRequested ? "Canceled" : "Contract interrupted");
                    RecordAttempt(token.IsCancellationRequested ? "cancelled" : "interrupted", verified);
                    throw;
                }

                void RecordAttempt(string outcome, long retained) => observations?.RecordAttempt(new(source.Kind, source.Endpoint,
                    requestedOffset, retained, Math.Max(0, writtenThrough - retained), ignoredMirrorPrefix, outcome));
            }
            throw new IOException(I18n.Diagnostic("The eD2k sources did not provide a complete file.", "0bd71f441ec4"), problem);
        }
        catch
        {
            output.SetLength(verified);
            throw;
        }

        async Task<string> VerifyFinal(Ed2kTransferObservations.Source? source)
        {
            output.Position = 0;
            var (actual, legacy) = await Ed2kFile.Hash(output, token);
            if (!digest.AsSpan().SequenceEqual(actual) && !digest.AsSpan().SequenceEqual(legacy))
                throw new PeerException(I18n.Diagnostic("The received file does not match the eD2k file hash.", "cf7d6f69be70"));
            observations?.VerifiedThrough(file.Size, source, "File checksum");
            observations?.VerifyFile();
            return Engine.SanitizeFileName(file.Name);
        }

        async IAsyncEnumerable<(Ed2kTransferObservations.Source Source, Func<Task> Receive)> Candidates()
        {
            foreach (var (peer, source) in links) yield return (source, () => ReceiveFromPeer(peer, source));
            if (web is not null)
                foreach (var (mirror, source) in webMirrors) yield return (source, () => ReceiveFromMirror(web, mirror, source));
            var peers = discoverWithOrigin is not null ? await discoverWithOrigin(file, token) :
                discover is not null ? (await discover(file, token)).Select(peer => new Ed2kDiscovery.FoundPeer(peer, false, false)).ToArray() : [];
            var candidates = peers.Where(peer => !sources.Contains(peer.Endpoint)).Select(peer => (peer.Endpoint,
                Source: new Ed2kTransferObservations.Source(peer switch
                {
                    { Server: true, Kad: true } => "eD2k server and Kad",
                    { Server: true } => "eD2k-Server",
                    { Kad: true } => "Kad",
                    _ => "Peer"
                }, peer.Endpoint.ToString()))).ToArray();
            foreach (var (_, source) in candidates) observations?.Register(source);
            foreach (var (peer, source) in candidates) yield return (source, () => ReceiveFromPeer(peer, source));
        }

        async Task ReceiveFromMirror(HttpClient http, Uri uri, Ed2kTransferObservations.Source source)
        {
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                timeout.CancelAfter(TimeSpan.FromSeconds(25));
                using var request = new HttpRequestMessage(HttpMethod.Get, uri);
                request.Options.Set(Transport.NoRedirect, true);
                request.Headers.AcceptEncoding.ParseAdd("identity");
                if (verified > 0) request.Headers.Range = new RangeHeaderValue(verified, file.Size - 1);
                using var reply = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
                if (reply.Content.Headers.ContentEncoding.Count > 0 ||
                    reply.Content.Headers.ContentType?.MediaType is "text/html" or "application/xhtml+xml")
                    throw new PeerException(I18n.Diagnostic("The HTTPS source provides an unexpected representation.", "eb1ff8103e4e"));
                long start;
                if (reply.StatusCode == HttpStatusCode.PartialContent && verified > 0 &&
                    reply.Content.Headers.ContentRange is { Unit: "bytes" } range &&
                    range.From == verified && range.To == file.Size - 1 && range.Length == file.Size)
                    start = verified;
                else if (reply.StatusCode == HttpStatusCode.OK) start = 0;
                else throw new PeerException(I18n.Diagnostic("The HTTPS source did not confirm the eD2k file or byte range.", "d8c749d107f8"));
                long length = file.Size - start;
                if (reply.Content.Headers.ContentLength is long reported && reported != length)
                    throw new PeerException(I18n.Diagnostic("The HTTPS source reports a different file size.", "f96c9ed78052"));
                observations?.Report(source, "Downloading");
                await using var input = await reply.Content.ReadAsStreamAsync(timeout.Token);
                var buffer = new byte[65536];
                // A mirror can ignore Range. Keep the verified local prefix and discard its duplicate bytes.
                while (ignoredMirrorPrefix < verified - start)
                {
                    int count = (int)Math.Min(pacer?.ReadSize(buffer.Length) ?? buffer.Length, verified - start - ignoredMirrorPrefix);
                    int read = await ReadMirror(count);
                    ignoredMirrorPrefix += read;
                    if (pacer is not null) await pacer.Pace(read, token);
                }
                int partIndex = (int)(verified / Ed2kFile.PartSize);
                var partHash = partHashes.Length == 0 ? null : new Md4();
                long transferred = verified;
                while (transferred < file.Size)
                {
                    long partEnd = partHash is null ? file.Size : Math.Min(file.Size, (partIndex + 1L) * Ed2kFile.PartSize);
                    int count = (int)Math.Min(pacer?.ReadSize(buffer.Length) ?? buffer.Length, partEnd - transferred);
                    int read = await ReadMirror(count);
                    if (pacer is not null) await pacer.Pace(read, token);
                    try { await output.WriteAsync(buffer.AsMemory(0, read), token); }
                    catch (IOException error) { throw new OutputException(error); }
                    transferred += read;
                    writtenThrough = transferred;
                    partHash?.Append(buffer.AsSpan(0, read));
                    if (partHash is not null && transferred == partEnd)
                    {
                        if (!partHash.Finish().AsSpan().SequenceEqual(partHashes[partIndex]))
                            throw new PeerException(I18n.Diagnostic("Some of the HTTPS source does not match the hash in the eD2k link.", "7c9b99835f1f"));
                        if (transferred < file.Size)
                        {
                            verified = (uint)transferred;
                            observations?.VerifiedThrough(verified, source, "Sub-checksum");
                        }
                        partIndex++;
                        partHash = new Md4();
                    }
                    progress(transferred, file.Size);
                }
                timeout.CancelAfter(TimeSpan.FromSeconds(10));
                if (await input.ReadAsync(buffer.AsMemory(0, 1), timeout.Token) != 0)
                    throw new PeerException(I18n.Diagnostic("The HTTPS source provided more bytes than specified in the eD2k link.", "0aac6e6b185c"));

                async ValueTask<int> ReadMirror(int count)
                {
                    timeout.CancelAfter(TimeSpan.FromSeconds(45));
                    int read = await input.ReadAsync(buffer.AsMemory(0, count), timeout.Token);
                    timeout.CancelAfter(Timeout.InfiniteTimeSpan);
                    if (read == 0) throw new PeerException(I18n.Diagnostic("The HTTPS source has terminated the download prematurely.", "f8e7b742426e"));
                    return read;
                }
            }
            catch (Exception error) when (error is HttpRequestException || error is IOException and not (OutputException or PeerException))
            { throw new PeerException(error.Message, error); }
        }

        async Task ReceiveFromPeer(IPEndPoint peer, Ed2kTransferObservations.Source source)
        {
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                timeout.CancelAfter(TimeSpan.FromSeconds(12));
                await using var wire = await dial(peer, timeout.Token);
                var hello = BuildHello(user);
                await Send(wire, Hello, hello, timeout.Token);
                await WaitFor(wire, HelloAnswer, digest, timeout.Token);
                await Send(wire, SelectFile, digest, timeout.Token);
                bool getHashes = recordHashset is not null && partHashes.Length == 0 && file.Size >= Ed2kFile.PartSize;
                if (getHashes) await Send(wire, HashSetRequest, digest, timeout.Token);
                await Send(wire, StartUpload, digest, timeout.Token);
                observations?.Report(source, "Wait for upload release");
                timeout.CancelAfter(TimeSpan.FromSeconds(80));
                await WaitFor(wire, AcceptUpload, digest, timeout.Token, getHashes ? LearnHashes : null);
                observations?.Report(source, "Downloading");
                uint limit = (uint)file.Size;
                uint cursor = verified;
                int part = partHashes.Length > 0 ? (int)(cursor / Ed2kFile.PartSize) : 0;
                var partHash = partHashes.Length > 0 ? new Md4() : null;
                byte[] request = new byte[40];
                digest.CopyTo(request, 0);
                while (cursor < limit)
                {
                    uint partEnd = partHash is null ? limit : (uint)Math.Min(file.Size, (part + 1L) * Ed2kFile.PartSize);
                    uint end = cursor + Math.Min((uint)MaxBlock, partEnd - cursor);
                    BinaryPrimitives.WriteUInt32LittleEndian(request.AsSpan(16), cursor);
                    BinaryPrimitives.WriteUInt32LittleEndian(request.AsSpan(28), end);
                    timeout.CancelAfter(TimeSpan.FromSeconds(20));
                    await Send(wire, RequestParts, request, timeout.Token);
                    while (cursor < end)
                    {
                        timeout.CancelAfter(TimeSpan.FromSeconds(20));
                        var body = await WaitFor(wire, SendingPart, digest, timeout.Token);
                        if (body.Length < 25 || !body.AsSpan(0, 16).SequenceEqual(digest) ||
                            BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(16)) != cursor)
                            throw new PeerException(I18n.Diagnostic("The eD2k source provided an unexpected block.", "01bc407c1ef6"));
                        uint next = BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(20));
                        if (next <= cursor || next > end || next - cursor != body.Length - 24)
                            throw new PeerException(I18n.Diagnostic("The eD2k source did not confirm the requested byte range.", "c79350e7c68d"));
                        timeout.CancelAfter(Timeout.InfiniteTimeSpan);
                        if (pacer is not null) await pacer.Pace(body.Length - 24, token);
                        try { await output.WriteAsync(body.AsMemory(24), token); }
                        catch (IOException error) { throw new OutputException(error); }
                        cursor = next;
                        writtenThrough = cursor;
                        partHash?.Append(body.AsSpan(24));
                        if (partHash is not null && cursor == partEnd)
                        {
                            if (!partHash.Finish().AsSpan().SequenceEqual(partHashes[part]))
                                throw new PeerException(I18n.Diagnostic("An eD2k part does not match the checksum in the file link.", "4b0822669d67"));
                            verified = cursor;
                            observations?.VerifiedThrough(verified, source, "Sub-checksum");
                            part++;
                            partHash = new Md4();
                        }
                        progress(cursor, file.Size);
                    }
                }
            }
            catch (IOException error) when (error is not (OutputException or PeerException))
            { throw new PeerException(error.Message, error); }
        }

        void LearnHashes(byte opcode, byte[] data)
        {
            if (opcode != HashSetAnswer || data.Length < 18 || !data.AsSpan(0, 16).SequenceEqual(digest) ||
                partHashes.Length > 0) return;
            int count = (int)((file.Size + Ed2kFile.PartSize - 1) / Ed2kFile.PartSize);
            bool aligned = file.Size % Ed2kFile.PartSize == 0;
            int reported = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(16, 2));
            if (reported != count && !(aligned && reported == count + 1) || data.Length != 18 + reported * 16) return;
            var supplied = new byte[reported][];
            for (int part = 0; part < reported; part++)
                supplied[part] = data.AsSpan(18 + part * 16, 16).ToArray();
            try { partHashes = AuthenticateHashes(supplied, file, count, aligned); }
            catch (FormatException) { return; }
            observations?.LearnedHashset();
            recordHashset?.Invoke(SavedHashsetPrefix + string.Join(':', partHashes.Select(Convert.ToHexStringLower)));
        }
    }

    private static async Task<(uint Verified, string Outcome)> ValidPrefix(FileStream data, byte[][] hashes, long fileSize, CancellationToken token)
    {
        var buffer = new byte[65536];
        long verified = 0;
        foreach (var digest in hashes)
        {
            int size = (int)Math.Min(fileSize - verified, Ed2kFile.PartSize);
            if (data.Length - verified < size)
                return ((uint)verified, data.Length == verified ? "verified-prefix" : "incomplete-part");
            var block = new Md4();
            for (int remaining = size; remaining > 0;)
            {
                int read = Math.Min(remaining, buffer.Length);
                await data.ReadExactlyAsync(buffer.AsMemory(0, read), token);
                block.Append(buffer.AsSpan(0, read));
                remaining -= read;
            }
            if (!block.Finish().AsSpan().SequenceEqual(digest)) return ((uint)verified, "checksum-mismatch");
            verified += size;
        }
        return ((uint)verified, data.Length > verified ? "trailing-data" : "verified-complete");
    }

    private sealed class PeerException(string message, Exception? inner = null) : IOException(message, inner);
    private sealed class OutputException(IOException inner) : IOException(I18n.Diagnostic("The eD2k part file could not be written.", "818be78d78a9"), inner);

    private static byte[] BuildHello(byte[] user)
    {
        // Hash length, user hash, no callback address or port, followed by name and version tags.
        return [16, .. user, 0, 0, 0, 0, 0, 0, 2, 0, 0, 0,
            2, 1, 0, 1, 13, 0, .. "MultiTunnelDL"u8, 3, 1, 0, 0x11, 0x3c, 0, 0, 0,
            0, 0, 0, 0, 0, 0];
    }

    private static async Task Send(Stream wire, byte opcode, byte[] body, CancellationToken token)
    {
        var frame = new byte[6 + body.Length];
        frame[0] = Protocol;
        BinaryPrimitives.WriteInt32LittleEndian(frame.AsSpan(1), body.Length + 1);
        frame[5] = opcode;
        body.CopyTo(frame, 6);
        await wire.WriteAsync(frame, token);
    }

    private static async Task<byte[]> WaitFor(Stream wire, byte expected, byte[] digest, CancellationToken token,
        Action<byte, byte[]>? observe = null)
    {
        var header = new byte[6];
        for (int attempt = 0; attempt < 128; attempt++)
        {
            var (mode, opcode, data) = await ReadPacket(wire, header, token);
            if (mode != Protocol) continue;
            if (opcode == NoFile && data.AsSpan().SequenceEqual(digest))
                throw new PeerException(I18n.Diagnostic("The eD2k source does not have this file.", "bec9a345900c"));
            if (opcode == OutOfParts) throw new PeerException(I18n.Diagnostic("The eD2k source has finished the upload.", "1817c94eeada"));
            if (opcode == expected) return data;
            observe?.Invoke(opcode, data);
        }
        throw new PeerException(I18n.Diagnostic("The eD2k source did not provide a suitable answer.", "99b76341b34a"));
    }

    private static async Task<(byte Mode, byte Opcode, byte[] Data)> ReadPacket(Stream wire, byte[] header, CancellationToken token)
    {
        await wire.ReadExactlyAsync(header, token).ConfigureAwait(false);
        int length = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(1, 4));
        if (header[0] is not (Protocol or 0xc5 or 0xd4) || length is < 1 or > MaxBlock + 25)
            throw new PeerException(I18n.Diagnostic("Invalid eD2k packet header.", "2c5ddc23657f"));
        var data = new byte[length - 1];
        await wire.ReadExactlyAsync(data, token).ConfigureAwait(false);
        return (header[0], header[5], data);
    }
}
