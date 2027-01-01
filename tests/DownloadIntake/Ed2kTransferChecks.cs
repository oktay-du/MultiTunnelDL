using System.Buffers.Binary;
using System.IO.Compression;
using System.Net;
using MultiTunnelDL.Core;

internal static class Ed2kTransferChecks
{
    internal static async Task Run(string directory)
    {
        await ReadBootstrapServerList(directory);
        byte[] data = "sixbytes"u8.ToArray();
        var (digest, _) = await Ed2kFile.Hash(new MemoryStream(data), default);
        var link = $"ed2k://|file|fixture.bin|{data.Length}|{Convert.ToHexString(digest)}|/|sources,127.0.0.1:5555,8.8.8.8:4662,1.1.1.1:4662|/";
        var output = Path.Combine(directory, "download.part");
        List<IPAddress> tried = [];
        List<MemoryStream> requests = [];
        List<long> progress = [];
        try
        {
            var name = await Ed2kTransfer.Save((peer, _) =>
            {
                tried.Add(peer.Address);
                var request = new MemoryStream();
                requests.Add(request);
                byte[] initial = tried.Count == 1 ? "bad"u8.ToArray() : data[..3];
                byte[] responses = [.. Frame(0x4c, new byte[30]), .. Frame(0x55, []),
                    .. Part(0, initial), .. Part(3, data[3..])];
                return Task.FromResult<Stream>(new FeatureBatchChecks.DuplexFixture(new MemoryStream(responses), request));
            }, link, output, (bytes, _) => progress.Add(bytes), null, default);
            if (name != "fixture.bin" || !File.ReadAllBytes(output).SequenceEqual(data) ||
                !tried.SequenceEqual([IPAddress.Parse("8.8.8.8"), IPAddress.Parse("1.1.1.1")]) ||
                !progress.SequenceEqual([0L, 3, data.Length, 0, 3, data.Length]))
                throw new Exception("The transfer did not reject the corrupt source or verify the fallback file.");
            foreach (var sent in requests)
                VerifyRequests(sent.ToArray(), digest, data.Length);
        }
        finally
        {
            foreach (var request in requests) request.Dispose();
        }

        await using var engine = new Engine(false, allowLocalTestProxy: false, offlineFixture: true);
        var bare = link[..link.IndexOf("|sources,", StringComparison.Ordinal)];
        var drafts = await engine.AnalyzeDownloads(Engine.ParseIntakeText(bare + "\n" + link.Replace("fixture.bin", "other.bin")), default);
        if (drafts.Downloads is not [{ Kind: "ed2k", FileName: "fixture.bin" }] || drafts.Issues.Length != 1)
            throw new Exception("eD2k links were not deduplicated by file hash and size in normal intake.");
        engine.QueuePreparedDownloads(drafts.Downloads, [null], new(StartPaused: true));
        if (Storage.Read().Jobs is not [{ Kind: "ed2k", Status: "Paused" }])
            throw new Exception("Native eD2k did not survive queue persistence.");
        var (ranges, rangeCount) = Engine.ComposeEd2kPartRanges([
            new(0, 0, 8, "Local", null, "part"), new(1, 8, 8, "Local", null, "part"),
            new(2, 16, 4, "Peer", "fixture.invalid", "file")]);
        if (rangeCount != 2 || ranges is not [{ FirstPart: 0, PartCount: 2, Bytes: 16 },
                { FirstPart: 2, PartCount: 1, Bytes: 4, Endpoint: "fixture.invalid" }])
            throw new InvalidOperationException("Adjacent eD2k parts may merge only when their source and verification agree.");
        await CheckPartRecovery(directory);
        await CheckMirrors(directory, data, digest);
        await CheckDiscovery(bare, data, digest, Part(0, data), directory);
        await CheckSearch(data, digest);
        await CheckNetworkProbes();
        Console.WriteLine("eD2k server and Kad keyword search, source discovery, verified transfers and queue import passed entirely offline.");

        byte[] Part(uint offset, byte[] bytes)
        {
            var body = new byte[24 + bytes.Length];
            digest.CopyTo(body, 0);
            BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(16), offset);
            BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(20), offset + (uint)bytes.Length);
            bytes.CopyTo(body, 24);
            return Frame(0x46, body);
        }
    }

    private static async Task ReadBootstrapServerList(string directory)
    {
        using var serverMet = new MemoryStream();
        using var writer = new BinaryWriter(serverMet);
        writer.Write((byte)0xe0);
        writer.Write(2u);
        writer.Write(IPAddress.Parse("192.168.1.2").GetAddressBytes());
        writer.Write((ushort)4661);
        writer.Write(0u);
        writer.Write(IPAddress.Parse("9.9.9.9").GetAddressBytes());
        writer.Write((ushort)4662);
        writer.Write(1u);
        writer.Write((byte)0x91); // Compact one-byte string tag with short numeric name.
        writer.Write((byte)1);
        writer.Write((byte)'x');
        var data = serverMet.ToArray();
        var path = Path.Combine(directory, "fixture-server.met");
        await File.WriteAllBytesAsync(path, data);
        if (!(await Engine.ReadEd2kServers(path)).SequenceEqual(["9.9.9.9:4662"]))
            throw new Exception("server.met did not preserve public IPv4 byte order or exclude a private server.");
        await File.WriteAllBytesAsync(path, data[..^1]);
        try
        {
            await Engine.ReadEd2kServers(path);
            throw new Exception("A truncated server.met was accepted.");
        }
        catch (EndOfStreamException) { }
    }

    private static async Task CheckDiscovery(string link, byte[] data, byte[] digest, byte[] part, string directory)
    {
        var server = IPEndPoint.Parse("9.9.9.9:4661");
        var serverPeer = IPEndPoint.Parse("8.8.8.8:4662");
        var seed = IPEndPoint.Parse("1.1.1.1:4672");
        var closer = IPEndPoint.Parse("1.0.0.1:4672");
        var kadPeer = IPEndPoint.Parse("4.2.2.2:4662");
        var target = WireHash(digest);
        var wrongTarget = (byte[])target.Clone();
        wrongTarget[0] ^= 1;
        var contact = new byte[25];
        target.CopyTo(contact, 0);
        closer.Address.GetAddressBytes().Reverse().ToArray().CopyTo(contact, 16);
        BinaryPrimitives.WriteUInt16LittleEndian(contact.AsSpan(20), 4672);
        contact[24] = 8;
        var nodes = new byte[12 + contact.Length];
        BinaryPrimitives.WriteInt32LittleEndian(nodes.AsSpan(4), 1);
        BinaryPrimitives.WriteInt32LittleEndian(nodes.AsSpan(8), 1);
        contact.CopyTo(nodes, 12);
        if (!Ed2kDiscovery.ReadNodesFile(nodes).SequenceEqual([closer]))
            throw new Exception("Kad nodes.dat did not decode the public UDP endpoint.");

        using var sent = new MemoryStream();
        byte[] found = [.. digest, 3, 8, 8, 8, 8, 0x36, 0x12, 127, 0, 0, 1, 0x36, 0x12, 3, 0, 0, 0, 0x36, 0x12];
        byte[] loginReply = Frame(0x40, [1, 0, 0, 0]);
        var stream = new FeatureBatchChecks.DuplexFixture(new MemoryStream([.. loginReply, .. Frame(0x42, found)]), sent);
        var fromNetwork = await Ed2kDiscovery.Find(Ed2kFile.Parse(link), [server], [seed],
            (endpoint, _) => endpoint.Equals(server) ? Task.FromResult<Stream>(stream) : throw new Exception("Unexpected server."),
            (node, _) => Task.FromResult<Transport.IProxyDatagrams>(new DatagramFixture(request => Reply(node, request))), default);
        if (!fromNetwork.SequenceEqual([serverPeer, kadPeer]))
            throw new Exception("Server and Kad lookup should return only dialable public sources.");
        var requests = sent.ToArray();
        int next = 5 + BinaryPrimitives.ReadInt32LittleEndian(requests.AsSpan(1));
        if (requests[5] != 1 || requests[next + 5] != 0x19 || !requests.AsSpan(next + 6, 16).SequenceEqual(digest) ||
            BinaryPrimitives.ReadInt32LittleEndian(requests.AsSpan(next + 22)) != data.Length)
            throw new Exception("eD2k server did not receive login and source lookup for the right hash and size.");

        string staging = Path.Combine(directory, "discovered.part");
        var saved = await Ed2kTransfer.Save((endpoint, _) =>
        {
            if (!endpoint.Equals(kadPeer)) throw new Exception("Download opened a source outside the discovery result.");
            return Task.FromResult<Stream>(new FeatureBatchChecks.DuplexFixture(
                new MemoryStream([.. Frame(0x4c, new byte[30]), .. Frame(0x55, []), .. part]), new MemoryStream()));
        }, link, staging, (_, _) => { }, null, default, discover: (file, _) =>
        {
            if (file.Digest != Convert.ToHexStringLower(digest))
                throw new Exception("Discovery received the wrong file.");
            return Task.FromResult(new[] { kadPeer });
        });
        if (saved != "fixture.bin" || !File.ReadAllBytes(staging).SequenceEqual(data))
            throw new Exception("The download did not use a discovered source or verify its content.");

        byte[][] Reply(IPEndPoint node, byte[] request)
        {
            if (request is [0xe4, 1] && node.Equals(seed))
            {
                byte[] body = [.. wrongTarget, 0, 0, 8, 1, 0, .. contact];
                using var compressed = new MemoryStream();
                using (var deflate = new ZLibStream(compressed, CompressionMode.Compress, leaveOpen: true))
                    deflate.Write(body);
                return [[0xe5, 0x09, .. compressed.ToArray()]];
            }
            if (request is [0xe4, 0x21, 2, ..] && request.AsSpan(3, 16).SequenceEqual(target) &&
                request.AsSpan(19).SequenceEqual(node.Equals(seed) ? wrongTarget : target))
                return [[0xe4, 0x29, .. target, 0]];
            if (request is not [0xe4, 0x34, ..] || !request.AsSpan(2, 16).SequenceEqual(target) ||
                BinaryPrimitives.ReadInt64LittleEndian(request.AsSpan(20)) != data.Length)
                throw new Exception("Unexpected Kad request.");
            if (!node.Equals(closer)) return [[0xe4, 0x3b, .. target, .. target, 0, 0]];
            byte[] direct = [.. target, 3, 9, 1, 0, 0xff, 1,
                3, 1, 0, 0xfe, 2, 2, 2, 4, 8, 1, 0, 0xfd, 0x36, 0x12];
            return [[0xe4, 0x3b, .. target, .. wrongTarget, 1, 0, .. direct],
                [0xe4, 0x3b, .. target, .. target, 1, 0, .. direct]];
        }
    }

    private static byte[] WireHash(byte[] digest)
    {
        var result = (byte[])digest.Clone();
        for (int i = 0; i < 16; i += 4) Array.Reverse(result, i, 4);
        return result;
    }

    private static async Task CheckNetworkProbes()
    {
        var server = IPEndPoint.Parse("9.9.9.9:4661");
        var node = IPEndPoint.Parse("1.1.1.1:4672");
        var tcp = await Ed2kDiscovery.Probe([server], [node], (_, _) => Task.FromResult<Stream>(
            new FeatureBatchChecks.DuplexFixture(new MemoryStream([.. Frame(0x40, [1, 0, 0, 0]), .. Frame(0x33, new byte[4])]),
                new MemoryStream())), null, default);
        var kad = await Ed2kDiscovery.Probe([], [node], (_, _) => throw new InvalidOperationException("TCP must be skipped"),
            (_, _) => Task.FromResult<Transport.IProxyDatagrams>(new DatagramFixture(packet => packet is [0xe4, 1]
                ? [[0xe4, 9, .. new byte[16], 0, 0, 8, 0, 0]] : throw new InvalidOperationException("Unexpected Kad request."))), default);
        if (tcp is not (1, 0) || kad is not (0, 1))
            throw new InvalidOperationException("eD2k TCP and Kad UDP need independent probe results.");
    }

    private static async Task CheckSearch(byte[] data, byte[] digest)
    {
        var keyword = new Md4();
        keyword.Append("fixture"u8);
        byte[] target = WireHash(keyword.Finish());
        var alternate = (byte[])digest.Clone();
        alternate[0] ^= 1;
        byte[] tags = [0x02, 1, 0, 1, 11, 0, .. "fixture.bin"u8.ToArray(), 0x03, 1, 0, 2,
            (byte)data.Length, 0, 0, 0, 0x03, 1, 0, 0x15, 7, 0, 0, 0];
        byte[] serverTags = [0x82, 1, .. tags[4..]];
        byte[] serverAnswer = [1, 0, 0, 0, .. digest, 0, 0, 0, 0, 0, 0, 3, 0, 0, 0, .. serverTags];
        using var sent = new MemoryStream();
        var stream = new FeatureBatchChecks.DuplexFixture(new MemoryStream([.. Frame(0x40, [1, 0, 0, 0]),
            .. Frame(0x33, serverAnswer)]), sent);
        var results = await Ed2kDiscovery.Search("Fixture", [IPEndPoint.Parse("9.9.9.9:4661")], [IPEndPoint.Parse("1.1.1.1:4672")],
            (_, _) => Task.FromResult<Stream>(stream),
            (_, _) => Task.FromResult<Transport.IProxyDatagrams>(new DatagramFixture(Reply)), default);
        if (results.Hits is not [{ Source: "eD2k-Server", Title: "fixture.bin", Seeders: 7 }, { Source: "Kad", Seeders: 7 }] ||
            Ed2kFile.Parse(results.Hits[0].Link).Digest != Convert.ToHexStringLower(digest) ||
            Ed2kFile.Parse(results.Hits[1].Link).Digest != Convert.ToHexStringLower(alternate) ||
            results.Hits.Any(hit => Ed2kFile.Parse(hit.Link).Size != data.Length))
            throw new Exception("Server/Kad search results did not turn into usable eD2k links.");
        var bytes = sent.ToArray();
        int request = 5 + BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(1));
        byte[] expression = [1, 7, 0, .. "Fixture"u8.ToArray()];
        if (bytes[request + 5] != 0x16 || !bytes.AsSpan(request + 6).SequenceEqual(expression))
            throw new Exception("The eD2k server search expression did not preserve the query.");

        byte[][] Reply(byte[] packet)
        {
            if (packet is [0xe4, 1]) return [[0xe4, 9, .. target, 0, 0, 8, 0, 0]];
            if (packet is [0xe4, 0x21, ..]) return [[0xe4, 0x29, .. target, 0]];
            if (packet is not [0xe4, 0x33, ..] || !packet.AsSpan(2, 16).SequenceEqual(target))
                throw new Exception("Kad search sent the wrong keyword hash.");
            return [[0xe4, 0x3b, .. target, .. target, 1, 0, .. WireHash(alternate), 3, .. tags]];
        }
    }

    private sealed class DatagramFixture(Func<byte[], byte[][]> reply) : Transport.IProxyDatagrams
    {
        private readonly Queue<byte[]> incoming = new();
        public Task SendPacket(byte[] packet, CancellationToken token)
        {
            foreach (var response in reply(packet)) incoming.Enqueue(response);
            return Task.CompletedTask;
        }
        public Task<byte[]> ReceivePacket(CancellationToken token) => Task.FromResult(incoming.Dequeue());
        public Task<byte[]> Exchange(byte[] packet, uint? transaction, CancellationToken token) => throw new NotSupportedException();
        public void Dispose() { }
    }

    private static async Task CheckMirrors(string directory, byte[] data, byte[] digest)
    {
        string link = $"ed2k://|file|mirrors.bin|{data.Length}|{Convert.ToHexString(digest)}|s=https://127.0.0.1/file|" +
            "s=http://unsafe.example/file|s=https://archive.example/wrong|s=https%3A%2F%2Farchive.example%2Fright%3Fsignature%3Da%252B|/";
        var selection = Ed2kTransfer.ReadSources(link);
        if (selection.Peers.Length != 0 || selection.Mirrors.Length != 2)
            throw new Exception("An eD2k link accepted a cleartext/local mirror or lost its protected web source.");
        using var fixture = new MirrorFixture(data);
        using var http = new HttpClient(fixture);
        var path = Path.Combine(directory, "ed2k-mirror.part");
        string name = await Ed2kTransfer.Save((_, _) => throw new InvalidOperationException("An HTTPS-only link dialed a raw peer."),
            link, path, (_, _) => { }, null, default, web: http);
        if (name != "mirrors.bin" || !File.ReadAllBytes(path).SequenceEqual(data) ||
            !fixture.Requests.SequenceEqual(["/wrong", "/right?signature=a%2B"]))
            throw new Exception("eD2k did not verify the web mirror, switch from a corrupt result, or preserve the signature.");
    }

    private sealed class MirrorFixture(byte[] data, int expectedStart = 0, bool ignoreRange = false) : HttpMessageHandler
    {
        public List<string> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            var url = request.RequestUri!;
            if (url.Host != "archive.example" || !request.Options.TryGetValue(Transport.NoRedirect, out var restricted) || !restricted)
                throw new InvalidOperationException("An eD2k mirror lost its address restrictions.");
            Requests.Add(url.PathAndQuery);
            if (expectedStart > 0)
            {
                if (request.Headers.Range?.Ranges.SingleOrDefault() is not { } requested ||
                    requested.From != expectedStart || requested.To != data.Length - 1)
                    throw new InvalidOperationException("An eD2k mirror did not request the exact remaining range.");
                if (!ignoreRange)
                {
                    var partial = new ByteArrayContent(data, expectedStart, data.Length - expectedStart);
                    partial.Headers.ContentRange = new(expectedStart, data.Length - 1, data.Length);
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.PartialContent) { Content = partial });
                }
            }
            byte[] content = (byte[])data.Clone();
            if (ignoreRange || url.AbsolutePath == "/wrong") content[0] ^= 0xff;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(content) });
        }
    }

    private static async Task CheckPartRecovery(string directory)
    {
        int partSize = Ed2kFile.PartSize;
        var bytes = new byte[partSize + 7];
        for (int i = 0; i < bytes.Length; i++) bytes[i] = (byte)(i % 251);
        var first = new Md4();
        first.Append(bytes.AsSpan(0, partSize));
        var second = new Md4();
        second.Append(bytes.AsSpan(partSize));
        byte[] firstHash = first.Finish(), secondHash = second.Finish();
        var (digest, _) = await Ed2kFile.Hash(new MemoryStream(bytes), default);
        string link = $"ed2k://|file|parts.bin|{bytes.Length}|{Convert.ToHexString(digest)}|p={Convert.ToHexString(firstHash)}:{Convert.ToHexString(secondHash)}|/|sources,8.8.8.8:4662,1.1.1.1:4662|/";
        string output = Path.Combine(directory, "recover-ed2k.part");
        List<MemoryStream> requests = [];
        List<long> progress = [];
        try
        {
            var recovered = new Ed2kTransferObservations();
            string name = await Ed2kTransfer.Save((_, _) => OpenPeer(requests.Count == 0, corrupt: requests.Count == 0),
                link, output, (position, _) => progress.Add(position), null, default, observations: recovered);
            if (name != "parts.bin" || !File.ReadAllBytes(output).SequenceEqual(bytes) ||
                requests.Count != 2 || FirstOffset(requests[0]) != 0 || FirstOffset(requests[1]) != partSize ||
                progress.Count(position => position == partSize) != 2)
                throw new Exception("An eD2k source switch did not preserve the checkpoint verified by its part hash.");
            if (recovered.Snapshot("fixture", false).Attempts is not
                [{ RequestedOffset: 0, DiscardedWrittenBytes: 7, Outcome: "rejected" }, { Outcome: "verified" } success] ||
                success.RequestedOffset != partSize || success.RetainedThrough != bytes.Length)
                throw new InvalidOperationException("The interrupted part must be attributed to the original eD2k source.");
            foreach (var request in requests) request.Dispose();
            requests.Clear();

            // Corrupt the second part on disk. A fresh transfer must verify the first part and request only the failed part.
            await using (var existing = File.OpenWrite(output))
            {
                existing.Position = partSize;
                existing.WriteByte((byte)~bytes[partSize]);
            }
            if (!Ed2kTransfer.CanResume(link, output))
                throw new Exception("An eD2k job with a local checkpoint and link hashset did not advertise recovery.");
            var resumed = new Ed2kTransferObservations();
            await Ed2kTransfer.Save((_, _) => OpenPeer(full: false, corrupt: false),
                link, output, (_, _) => { }, null, default, observations: resumed);
            if (resumed.Snapshot("fixture", false) is not { HashsetOrigin: "link", ResumeCheck: { DiscardedBytes: 7, Outcome: "checksum-mismatch" } })
                throw new InvalidOperationException("The eD2k receipt must distinguish verified local parts and rejected resume bytes.");
            if (requests.Count != 1 || FirstOffset(requests[0]) != partSize || !File.ReadAllBytes(output).SequenceEqual(bytes))
                throw new Exception("eD2k recovery resumed an unverified part after restart.");
            await using (var existing = File.OpenWrite(output)) existing.SetLength(partSize);
            var mirrorLink = link[..link.IndexOf("|/|sources", StringComparison.Ordinal)] + "|s=https://archive.example/remaining|/";
            using var range = new MirrorFixture(bytes, expectedStart: partSize);
            using var http = new HttpClient(range);
            await Ed2kTransfer.Save((_, _) => throw new InvalidOperationException("A mirror-only eD2k file opened a peer."),
                mirrorLink, output, (_, _) => { }, null, default, web: http);
            if (!File.ReadAllBytes(output).SequenceEqual(bytes) || !range.Requests.SequenceEqual(["/remaining"]))
                throw new Exception("The HTTPS mirror did not append only the missing verified range.");
            await using (var existing = File.OpenWrite(output)) existing.SetLength(partSize);
            using var fullResponse = new HttpClient(new MirrorFixture(bytes, expectedStart: partSize, ignoreRange: true));
            var mirrorAttempt = new Ed2kTransferObservations();
            await Ed2kTransfer.Save((_, _) => throw new InvalidOperationException("A mirror-only eD2k file opened a peer."),
                mirrorLink, output, (_, _) => { }, null, default, fullResponse, observations: mirrorAttempt);
            if (!File.ReadAllBytes(output).SequenceEqual(bytes) || mirrorAttempt.Snapshot("fixture", false).Attempts is not
                [{ Outcome: "verified", DiscardedWrittenBytes: 0 } full] || full.IgnoredMirrorPrefixBytes != partSize)
                throw new InvalidOperationException("A mirror that ignores Range must preserve the already checked local prefix.");
            try
            {
                Ed2kTransfer.ReadSources(link.Replace(Convert.ToHexString(firstHash), new string('0', 32), StringComparison.Ordinal));
                throw new InvalidOperationException("An eD2k hashset that disagreed with the file hash was accepted.");
            }
            catch (FormatException) { }
        }
        finally { foreach (var request in requests) request.Dispose(); }

        Task<Stream> OpenPeer(bool full, bool corrupt)
        {
            var incoming = new MemoryStream();
            incoming.Write(Frame(0x4c, new byte[30]));
            incoming.Write(Frame(0x55, []));
            for (int cursor = full ? 0 : partSize; cursor < bytes.Length;)
            {
                int end = Math.Min(cursor + 184320, cursor < partSize ? partSize : bytes.Length);
                var part = new byte[24 + end - cursor];
                digest.CopyTo(part, 0);
                BinaryPrimitives.WriteUInt32LittleEndian(part.AsSpan(16), (uint)cursor);
                BinaryPrimitives.WriteUInt32LittleEndian(part.AsSpan(20), (uint)end);
                bytes.AsSpan(cursor, end - cursor).CopyTo(part.AsSpan(24));
                if (corrupt && cursor >= partSize) part[24] ^= 0xff;
                incoming.Write(Frame(0x46, part));
                cursor = end;
            }
            incoming.Position = 0;
            var request = new MemoryStream();
            requests.Add(request);
            return Task.FromResult<Stream>(new FeatureBatchChecks.DuplexFixture(incoming, request));
        }

        static uint FirstOffset(MemoryStream messages)
        {
            ReadOnlySpan<byte> pending = messages.ToArray();
            while (pending.Length >= 6)
            {
                int length = BinaryPrimitives.ReadInt32LittleEndian(pending[1..]);
                if (pending[5] == 0x47) return BinaryPrimitives.ReadUInt32LittleEndian(pending[22..]);
                pending = pending[(5 + length)..];
            }
            throw new InvalidOperationException("The fixture did not contain a file request.");
        }
    }

    private static byte[] Frame(byte opcode, byte[] body)
    {
        byte[] frame = new byte[6 + body.Length];
        frame[0] = 0xe3;
        BinaryPrimitives.WriteInt32LittleEndian(frame.AsSpan(1), body.Length + 1);
        frame[5] = opcode;
        body.CopyTo(frame, 6);
        return frame;
    }

    private static void VerifyRequests(ReadOnlySpan<byte> trace, byte[] hash, int size)
    {
        foreach (int opcode in new[] { 1, 0x4f, 0x54, 0x47 })
        {
            if (trace.Length < 6 || trace[0] != 0xe3 || trace[5] != opcode)
                throw new Exception("Unexpected eD2k opcode in simulated upload session.");
            int length = BinaryPrimitives.ReadInt32LittleEndian(trace[1..]) - 1;
            var body = trace.Slice(6, length);
            if (opcode != 1 && !body[..16].SequenceEqual(hash) || opcode == 0x47 &&
                (BinaryPrimitives.ReadInt32LittleEndian(body[16..]) != 0 || BinaryPrimitives.ReadInt32LittleEndian(body[28..]) != size))
                throw new Exception("The eD2k request selected the wrong file or byte range.");
            trace = trace[(6 + length)..];
        }
        if (!trace.IsEmpty) throw new Exception("Unexpected eD2k request after the requested file was received.");
    }
}
