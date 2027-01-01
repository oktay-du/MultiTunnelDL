using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using MultiTunnelDL.Core;

internal static class GnutellaOfflineChecks
{
    internal static async Task Run(string directory)
    {
        const string digest = "VGMT4NSHA2AWVOR6EVYXQUGCNSONBWE5"; // SHA-1 of "abc", in base32.
        byte[] payload = "abc"u8.ToArray();
        CheckShareWire(digest);
        await CheckPublicationWire(digest);
        await GnutellaOobOfflineChecks.Run(digest);
        await GnutellaThexOfflineChecks.Run(directory);
        using var handshake = new MemoryStream("GNUTELLA/0.6 200 OK\r\nX-Ultrapeer: True\r\n\r\n"u8.ToArray());
        using var sent = new MemoryStream();
        using var wire = new FeatureBatchChecks.DuplexFixture(handshake, sent);
        if (await Gnutella.ConnectLeaf(wire, default) != true ||
            !Encoding.ASCII.GetString(sent.ToArray()).EndsWith("GNUTELLA/0.6 200 OK\r\nX-Ultrapeer: False\r\n\r\n", StringComparison.Ordinal))
            throw new InvalidOperationException("The Gnutella handshake must negotiate a leaf role.");
        byte[] fields = [1, 0xca, 0x18, 8, 8, 4, 4, 0, 0, 0, 0, 7, 0, 0, 0, 3, 0, 0, 0];
        byte[] name = "example.txt\0"u8.ToArray();
        byte[] huge = Encoding.ASCII.GetBytes($"urn:sha1:{digest}\0");
        byte[] vendor = [.. "TEST"u8, 2, 0, 0];
        byte[] servent = new byte[16];
        byte[] queryHit = [.. fields, .. name, .. huge, .. vendor, .. servent];
        var result = Gnutella.ReadHits(queryHit).Single();
        if (result.Name != "example.txt" || result.Size != 3 || result.Index != 7 ||
            result.Digest != Convert.ToHexStringLower(SHA1.HashData(payload)) || Gnutella.Parse(result.Link) != result)
            throw new InvalidOperationException("Gnutella metadata must preserve file name, index, size and SHA-1.");
        var alternate = result with { Peer = new IPEndPoint(IPAddress.Parse("1.1.1.1"), 6346) };
        var fixedTree = result with { TigerRoot = Gnutella.EncodeTigerRoot(new byte[24]) };
        var incompatible = alternate with { TigerRoot = Gnutella.EncodeTigerRoot(Enumerable.Repeat((byte)7, 24).ToArray()) };
        if (Gnutella.FileAlternates(fixedTree, [incompatible.Link, alternate.Link], requireMatch: false) is not [var verifiedCandidate] ||
            verifiedCandidate != alternate)
            throw new InvalidOperationException("A conflicting Tiger assertion must not replace a matching file source.");
        var found = Engine.BuildGnutellaHits([(result, null), (result, "fixture:1"), (result, "fixture:1"), (alternate, "fixture:2")],
            new("test-route", "Test route"), includePush: false, DateTimeOffset.UnixEpoch);
        if (found.FirstOrDefault(hit => hit.Link == result.Link)?.GnutellaDiscovery is not
            { RouteId: "test-route", UdpObserved: true, Ultrapeers: ["fixture:1"] } ||
            found.FirstOrDefault(hit => hit.Link == alternate.Link)?.GnutellaDiscovery is not
            { UdpObserved: false, Ultrapeers: ["fixture:2"] })
            throw new InvalidOperationException("TCP and UDP evidence must be retained for the same peer without double counting.");
        if (!Gnutella.FileAlternates(result, [result.Link, alternate.Link, alternate.Link], requireMatch: true).SequenceEqual([alternate]) ||
            Gnutella.FileAlternates(result, [(alternate with { Size = alternate.Size + 1 }).Link], requireMatch: false).Length != 0)
            throw new InvalidOperationException("Stored Gnutella sources must share identity and preserve only a distinct matching peer.");
        try
        {
            _ = Gnutella.FileAlternates(result, [(alternate with { Size = alternate.Size + 1 }).Link], requireMatch: true);
            throw new InvalidOperationException("An alternate link with the wrong size was accepted.");
        }
        catch (FormatException) { }
        byte[] binaryHash = [0xc3, 0x81, (byte)'H', 0x55, 1, .. SHA1.HashData(payload), 0];
        if (Gnutella.ReadHits([.. fields, .. name, .. binaryHash, .. vendor, .. servent]).Single().Sha1 != digest)
            throw new InvalidOperationException("The GGEP H extension must match the textual URN.");

        byte[] largeFields = [.. fields];
        largeFields.AsSpan(15, 4).Fill(0xff);
        byte[] largeHit = [.. largeFields, .. name, .. huge[..^1], 0x1c, 0xc3, 0xc2, .. "LF"u8,
            0x46, 1, 1, 1, 3, 0x40, 0x01, 0, .. vendor, .. servent];
        var large = Gnutella.ReadHits(largeHit).Single();
        if (large.Size != 5L * 1024 * 1024 * 1024 || Gnutella.Parse(large.Link) != large ||
            Gnutella.ReadHits([.. largeFields, .. name, .. huge, .. vendor, .. servent]).Length != 0)
            throw new InvalidOperationException("Large Gnutella files must use a valid 64-bit GGEP LF extension.");

        queryHit[^17] = queryHit[^18] = 1;
        if (Gnutella.ReadHits(queryHit).Length != 0)
            throw new InvalidOperationException("A push-only hit must stay out of the direct download list.");
        fields[3] = 127;
        fields[4] = fields[5] = 0;
        fields[6] = 1;
        if (Gnutella.ReadHits([.. fields, .. name, .. huge, .. vendor, .. servent]).Length != 0)
            throw new InvalidOperationException("A non-public result must never become a direct file source.");

        const string clientId = "00112233445566778899AABBCCDDEEFF";
        byte[] descriptor = [.. "LIME"u8, 4, 0x21, 0x21, 1, 0, 0,
            0xc3, 0x84, .. "PUSH"u8, 0x4c, 1, 1, 1, 1, 0xca, 0x18, 10, 0, 0, 2, 0xca, 0x18, 0];
        var pushed = Gnutella.ReadHits([.. fields, .. name, .. huge, .. descriptor, .. Convert.FromHexString(clientId)],
            includePush: true).Single();
        var proxy = new IPEndPoint(IPAddress.Parse("1.1.1.1"), 6346);
        if (pushed.Peer is not null || pushed.PushId != clientId || pushed.PushProxies?.Single().Equals(proxy) != true ||
            Gnutella.Parse(pushed.Link).Link != pushed.Link || pushed.Sha1 != digest)
            throw new InvalidOperationException("A Push hit must retain the client and public proxy while keeping the declared address out of the download route.");
        byte[] both = [.. descriptor];
        both[5] = both[6] = 0x20;
        var mixed = Gnutella.ReadHits([.. largeFields, .. name, .. huge, .. both, .. Convert.FromHexString(clientId)], includePush: true);
        if (mixed.Length != 0)
            throw new InvalidOperationException("A proxy must not rescue a file whose size is missing.");
        fields[3] = 8;
        fields[4] = 8;
        fields[5] = fields[6] = 4;
        mixed = Gnutella.ReadHits([.. fields, .. name, .. huge, .. both, .. Convert.FromHexString(clientId)], includePush: true);
        if (mixed.Length != 2 || mixed[0].Peer is null || mixed[1].PushId != clientId)
            throw new InvalidOperationException("A valid push proxy can supplement an advertised direct source.");
        var callback = new IPEndPoint(IPAddress.Parse("8.8.4.4"), 6346);
        byte[] push = Gnutella.PushFrame(clientId, 7, callback, servent);
        if (push.Length != 49 || push[16] != 0x40 || push[19] != 26 ||
            !push.AsSpan(23, 16).SequenceEqual(Convert.FromHexString(clientId)) ||
            !push.AsSpan(39).SequenceEqual(new byte[] { 7, 0, 0, 0, 8, 8, 4, 4, 0xca, 0x18 }))
            throw new InvalidOperationException("The Gnutella Push frame has incorrect address, message length or byte order.");
        using var proxyRequest = Gnutella.PushProxyRequest(proxy, clientId, callback);
        if (proxyRequest.Method != HttpMethod.Head ||
            proxyRequest.RequestUri?.PathAndQuery != "/gnutella/push-proxy?ServerId=AAISEM2EKVTHPCEZVK54ZXPO74" ||
            proxyRequest.Headers.GetValues("X-Node").Single() != callback.ToString())
            throw new InvalidOperationException("The Push-Proxy request must encode the client ID and forwarded endpoint.");
        using var legacyProxy = Gnutella.PushProxyRequest(proxy, clientId, callback, legacy: true, index: 7);
        if (legacyProxy.Method != HttpMethod.Get || legacyProxy.RequestUri?.PathAndQuery != $"/gnet/push-proxy?guid={clientId}&file=7" ||
            !Gnutella.ProxyAccepted(HttpStatusCode.NonAuthoritativeInformation) || Gnutella.ProxyAccepted(HttpStatusCode.Gone))
            throw new InvalidOperationException("The gtk-gnutella Push-Proxy fallback must handle a relayed 203 response.");
        using var giv = new MemoryStream(Encoding.ASCII.GetBytes($"GIV 7:{clientId}/legacy%20file.txt\n\nNEXT"));
        if (await Gnutella.ReadGiv(giv, clientId, 7, default) is not { Index: 7, LegacyName: "legacy file.txt" } || giv.ReadByte() != 'N')
            throw new InvalidOperationException("GIV must consume its own lines and preserve the following bytes.");
        using var wrongGiv = new MemoryStream(Encoding.ASCII.GetBytes($"GIV 8:{clientId}/file\r\n\r\n"));
        if (await Gnutella.ReadGiv(wrongGiv, clientId, 7, default) is not null)
            throw new InvalidOperationException("GIV must reject an unrelated file index.");

        string staging = Path.Combine(directory, ".dna-gnutella-offline.part");
        await File.WriteAllBytesAsync(staging, payload[..1]);
        using var pacer = new DownloadPacer();
        using var good = new HttpClient(new PeerFixture(payload, corrupt: false));
        await GnutellaDownload.Save(good, result, staging, (_, _) => { }, pacer, default);
        if (!File.ReadAllBytes(staging).AsSpan().SequenceEqual(payload))
            throw new InvalidOperationException("The legacy HTTP endpoint must resume from the range and verify the complete result.");

        await File.WriteAllBytesAsync(staging, payload[..1]);
        using var reverseResponse = new MemoryStream(Encoding.ASCII.GetBytes($"GIV 7:{clientId}/legacy.txt\n\n" +
            "HTTP/1.1 206 Partial Content\r\nContent-Length: 2\r\nContent-Range: bytes 1-2/3\r\nConnection: close\r\n\r\nbc"));
        using var reverseRequest = new MemoryStream();
        using var reverseWire = new FeatureBatchChecks.DuplexFixture(reverseResponse, reverseRequest);
        var accepted = await Gnutella.ReadGiv(reverseWire, clientId, 7, default) ??
            throw new InvalidOperationException("The reverse transfer fixture has no GIV.");
        using var callbackClient = GnutellaDownload.UseCallback(reverseWire);
        await GnutellaDownload.Save(callbackClient, pushed with { Name = accepted.LegacyName!, Index = accepted.Index },
            staging, (_, _) => { }, pacer, default, preferIndexed: true);
        string reverseHttp = Encoding.ASCII.GetString(reverseRequest.ToArray());
        if (!reverseHttp.StartsWith("GET /get/7/legacy.txt HTTP/1.1\r\n", StringComparison.Ordinal) ||
            !reverseHttp.Contains("Range: bytes=1-2", StringComparison.OrdinalIgnoreCase) ||
            !File.ReadAllBytes(staging).AsSpan().SequenceEqual(payload))
            throw new InvalidOperationException("A Gnutella callback must send the indexed range request over the same accepted stream.");

        await File.WriteAllBytesAsync(staging, payload[..1]);
        using var closedReply = new MemoryStream("HTTP/1.1 404 Not Found\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"u8.ToArray());
        using var closedRequest = new MemoryStream();
        using var closedWire = new FeatureBatchChecks.DuplexFixture(closedReply, closedRequest);
        using var closingClient = GnutellaDownload.UseCallback(closedWire);
        try
        {
            await GnutellaDownload.Save(closingClient, pushed, staging, (_, _) => { }, pacer, default);
            throw new InvalidOperationException("A closed Gnutella callback must request new GIV for an alternate HTTP path.");
        }
        catch (GnutellaDownload.CallbackPathRetry retry) when (retry.PreferIndexed)
        {
            string firstRequest = Encoding.ASCII.GetString(closedRequest.ToArray());
            if (!firstRequest.StartsWith("GET /uri-res/N2R?", StringComparison.Ordinal) ||
                firstRequest.Contains("GET /get/", StringComparison.Ordinal) || new FileInfo(staging).Length != 1)
                throw new InvalidOperationException("An alternate callback path must keep the resume data and avoid reusing the closed connection.");
        }

        await File.WriteAllBytesAsync(staging, payload[..1]);
        using var bad = new HttpClient(new PeerFixture(payload, corrupt: true));
        try
        {
            await GnutellaDownload.Save(bad, result, staging, (_, _) => { }, pacer, default);
            throw new InvalidOperationException("An invalid SHA-1 file was accepted.");
        }
        catch (IOException error) when (error.Message.Contains("SHA-1", StringComparison.Ordinal))
        {
            if (new FileInfo(staging).Length != 0)
                throw new InvalidOperationException("A digest failure must discard the invalid resume data.");
        }
        await CheckSettings(pushed);
        await CheckRestart(directory, pushed);
        Console.WriteLine("Gnutella query-hit and SHA-1 resume fixtures passed.");
    }

    private static async Task CheckPublicationWire(string digest)
    {
        var shared = Gnutella.ShareEntry(1, new("fixture", "", "example.txt", 3, digest));
        byte[] patch = Gnutella.ShareRoutingPatch([shared]);
        var endpoint = new IPEndPoint(IPAddress.Parse("8.8.4.4"), 6346);
        byte[] queryBody = [0, 0, .. "example"u8, 0];
        byte[] query = new byte[23 + queryBody.Length];
        query[16] = 0x80;
        System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(query.AsSpan(19), queryBody.Length);
        queryBody.CopyTo(query, 23);
        byte[] bye = new byte[23];
        bye[16] = 2;
        using var read = new MemoryStream([.. "GNUTELLA/0.6 200 OK\r\nX-Ultrapeer: True\r\nX-Query-Routing: 0.1\r\n\r\n"u8, .. query, .. bye]);
        using var written = new MemoryStream();
        using var accepted = new FeatureBatchChecks.DuplexFixture(read, written);
        bool announced = false;
        int hits = 0;
        await Gnutella.PublishShares(accepted, endpoint, new byte[16], [shared], patch, 256,
            () => announced = written.ToArray().AsSpan().IndexOf(patch) >= 0, count => hits += count, default);
        if (!announced || hits != 1) throw new InvalidOperationException("QRP is recorded after the patch and the matching result is counted once.");

        using var leaf = new MemoryStream("GNUTELLA/0.6 200 OK\r\nX-Ultrapeer: False\r\nX-Query-Routing: 0.1\r\n\r\n"u8.ToArray());
        using var rejectedBytes = new MemoryStream();
        using var rejected = new FeatureBatchChecks.DuplexFixture(leaf, rejectedBytes);
        try
        {
            await Gnutella.PublishShares(rejected, endpoint, new byte[16], [shared], patch, 256,
                () => throw new InvalidOperationException("Leaf publication was announced."), _ => { }, default);
            throw new InvalidOperationException("An explicitly declared leaf accepted QRP.");
        }
        catch (IOException error) when (error.Message.Contains("not a Gnutella ultrapeer", StringComparison.Ordinal)) { }
        if (rejectedBytes.ToArray().AsSpan().IndexOf(patch) >= 0)
            throw new InvalidOperationException("The reviewed share patch was sent to a declared leaf.");
    }

    private static void CheckShareWire(string digest)
    {
        const string tigerRoot = "LWPNACQDBZRYXW3VHJVCJ64QBZNGHOHHHZWCLNQ";
        const string otherRoot = "VK54ZIEEVTWNAUI5D5RDFIL37LX2IQNSTAXFKSA";
        var file = new GnutellaShare("fixture", "", "Über TV Beispiel.mkv", 5L * 1024 * 1024 * 1024, digest);
        var shared = Gnutella.ShareEntry(4, file, tigerRoot);
        byte[] textQuery = [0, 0, .. "uber beispiel"u8, 0];
        byte[] hashQuery = [0, 0, (byte)'\\', 0, .. Encoding.ASCII.GetBytes($"urn:sha1:{digest}")];
        byte[] bitprintQuery = [0, 0, (byte)'\\', 0, .. Encoding.ASCII.GetBytes($"urn:bitprint:{digest}.{tigerRoot}"), 0];
        byte[] wrongTigerQuery = [0, 0, (byte)'\\', 0, .. Encoding.ASCII.GetBytes($"urn:bitprint:{digest}.{otherRoot}")];
        if (Gnutella.ShareRoutingPatch([shared]).All(value => value == 0) ||
            Gnutella.MatchShareQuery(textQuery, [shared]).Single() != shared ||
            Gnutella.MatchShareQuery(hashQuery, [shared]).Single() != shared ||
            Gnutella.MatchShareQuery(bitprintQuery, [shared]).Single() != shared ||
            Gnutella.MatchShareQuery(wrongTigerQuery, [shared]).Length != 0 ||
            Gnutella.MatchShareQuery([0, 0, .. "tv"u8, 0], [shared]).Single() != shared ||
            Gnutella.MatchShareQuery([0, 0, .. "tv hd"u8, 0], [shared]).Length != 0 ||
            Gnutella.MatchShareQuery([0, 0, 0, 0], [shared]).Length != 0)
            throw new InvalidOperationException("QRP and query matching must offer only selected files by word or SHA-1.");
        var endpoint = new IPEndPoint(IPAddress.Parse("8.8.4.4"), 6346);
        byte[] reply = Gnutella.ShareQueryHit(new byte[16], 2, endpoint, Enumerable.Repeat((byte)1, 16).ToArray(), [shared], 256);
        if (Gnutella.ReadHits(reply.AsSpan(23)).Single() is not { Index: 4, Size: 5368709120L, Name: "Über TV Beispiel.mkv" } offered ||
            offered.Peer?.Equals(endpoint) != true || offered.Sha1 != digest || offered.TigerRoot != tigerRoot || reply[17] != 3)
            throw new InvalidOperationException("The published query hit must preserve the endpoint and the 64-bit file size.");
        if (!Gnutella.ShareRange("bytes=3-", 10, out long offset, out long length) || offset != 3 || length != 7 ||
            !Gnutella.ShareRange("bytes=-2", 10, out offset, out length) || offset != 8 || length != 2 ||
            Gnutella.ShareRange("bytes=0-1,3-5", 10, out _, out _) || Gnutella.ShareRange("bytes=10-", 10, out _, out _))
            throw new InvalidOperationException("The shared HTTP endpoint must honor a single byte range safely.");
    }

    private static async Task CheckSettings(Gnutella.FileLink pushed)
    {
        await using var engine = new Engine(autoStart: false, allowLocalTestProxy: false, offlineFixture: true);
        var defaults = engine.GetGnutellaSettings();
        if (defaults.Push is not null || defaults.Mojito is not null)
            throw new InvalidOperationException("Legacy state must start with optional Gnutella protocols disabled.");
        engine.SetGnutellaSettings(true, ["8.8.4.4:6346"], useHostVpn: true);
        engine.SetGnutellaPush(true, useSocksBind: true);
        engine.SetGnutellaMojito(true, ["9.9.9.9:7646"], lookupForDownloads: true);
        engine.SetGnutellaSettings(true, ["1.1.1.1:6346"]);
        var updated = engine.SetGnutellaPush(false);
        var stored = Storage.Read().Settings;
        if (updated is not { Enabled: true, Peers: ["1.1.1.1:6346"], Push: { Enabled: false, UseSocksBind: true }, UseHostVpn: true,
                Mojito: { Enabled: true, Nodes: ["9.9.9.9:7646"], LookupForDownloads: true } } ||
            stored.GnutellaPush?.Enabled != false || stored.GnutellaMojito?.LookupForDownloads != true || !stored.GnutellaUseHostVpn)
            throw new InvalidOperationException("Editing Gnutella peers must preserve the selected route, Push and Mojito options across persistence.");
        if (engine.GetGnutellaStatus() is not { RouteMode: "windows-vpn", RouteReady: false, RouteCode: "waiting-route",
                PushCode: "disabled", MojitoCode: "waiting-route" })
            throw new InvalidOperationException("The local Gnutella status must represent the selected VPN without assuming that it is connected.");
        if (Engine.GetSavedGnutellaStatus() is not { RouteMode: "windows-vpn", RouteReady: false, RouteCode: "saved-only" })
            throw new InvalidOperationException("A standalone status read must describe saved configuration without starting an engine.");
        var host = new HostVpnView(true, "VPN", "VPN", "WLAN", [new("VPN", "vpn", true, "", "WireGuard")],
            "auto", "vpn", [], false, true);
        if (!Engine.GnutellaHostReady(host) || Engine.GnutellaHostReady(host with { DefaultIpv4 = "WLAN", DefaultIpv6 = "VPN" }) ||
            Engine.GnutellaHostReady(host with { ProtectionInstalled = false }))
            throw new InvalidOperationException("Gnutella over Windows must require a filtered VPN IPv4 route even when IPv6 uses a different adapter.");
        var draft = (await engine.PrepareDownloads([new(pushed.Link)], default)).Single();
        var preview = await engine.CheckIntakeFile(draft, Engine.LauncherWindowsVpn, null, default);
        if (preview.Length != pushed.Size || preview.Status != "unknown")
            throw new InvalidOperationException("The link collector must present Push metadata without attempting HTTP or reporting a verified peer.");
    }

    private static async Task CheckRestart(string directory, Gnutella.FileLink pushed)
    {
        const string id = "gnutella-restart-fixture";
        string staging = Path.Combine(directory, $".dna-{id}.part");
        await File.WriteAllBytesAsync(staging, "ab"u8.ToArray());
        var state = Storage.Read();
        state.Jobs.Add(new(id, pushed.Link, "gnutella") { Kind = "gnutella", File = staging, Status = "Downloading" });
        Storage.Save(state);
        await using var restarted = new Engine(autoStart: false, allowLocalTestProxy: false, offlineFixture: true);
        if (restarted.Snapshot().Jobs.Single(job => job.Id == id) is not { Status: "Paused", Bytes: 2 } || !File.Exists(staging))
            throw new InvalidOperationException("Restarting during Gnutella Push must preserve the partial file for HTTP range resume.");
    }

    private sealed class PeerFixture(byte[] bytes, bool corrupt) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.RequestUri is not { Host: "8.8.4.4", Port: 6346 } ||
                request.Headers.Range?.Ranges.Single() is not { From: 1, To: 2 } ||
                !request.Options.TryGetValue(Transport.NoRedirect, out bool noRedirect) || !noRedirect)
                throw new InvalidOperationException("Gnutella resume used an unexpected endpoint or byte range.");
            if (request.RequestUri.AbsolutePath == "/uri-res/N2R")
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
            if (request.RequestUri.AbsolutePath != "/get/7/example.txt")
                throw new InvalidOperationException("Gnutella did not use the legacy peer's announced file index.");
            var content = new ByteArrayContent(corrupt ? "bx"u8.ToArray() : bytes[1..]);
            content.Headers.ContentRange = new ContentRangeHeaderValue(1, 2, 3);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.PartialContent) { Content = content });
        }
    }
}
