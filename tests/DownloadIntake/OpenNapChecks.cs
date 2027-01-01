using System.Net;
using MultiTunnelDL.Core;

internal static class OpenNapChecks
{
    internal static async Task Run(string directory)
    {
        var stoppedWithoutOwner = await Commands.ReadSavedQuery(["opennap", "stop-upload", Guid.NewGuid().ToString("N")], default);
        if (stoppedWithoutOwner is not { Ok: true } ||
            System.Text.Json.JsonSerializer.Serialize(stoppedWithoutOwner.Result) != "{\"stopRequested\":false}")
            throw new InvalidOperationException("Stopping an upload with no running server must return a saved-state response.");
        var state = Storage.Read();
        state.Profiles.Add(new("private-catalog-route", "Private catalogue test", "socks5",
            "socks5://profile-gateway.example.invalid:10443") { Enabled = true, ExitAddress = "203.0.113.44" });
        state.TorrentTrackerSources.Add(new("catalog-duplicate-exit", "https://203.0.113.44/announce", null, false, []));
        Storage.Save(state);
        await using var engine = new Engine(false, allowLocalTestProxy: false, offlineFixture: true);
        await WinMxWsxChecks.Run(engine, directory);
        await WinMxWpnChecks.Run(directory);
        var server = engine.OpenNapStart("127.0.0.1", 0, 0, "test-secret");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(25));
        var token = timeout.Token;
        string endpoint = server.Address + ":" + server.ServerPort;
        var address = IPEndPoint.Parse(endpoint);
        byte[] payload = "123 bytes starting with digits\r\n"u8.ToArray();
        string original = Path.Combine(directory, "open nap example.txt");
        string output = Path.Combine(directory, "received.txt");
        await File.WriteAllBytesAsync(original, payload, token);
        var share = await engine.OpenNapShareFile(original, token);

        try
        {
            await engine.SearchOpenNap(endpoint, "wrong", "incorrect", "example", token);
            throw new InvalidOperationException("Foreign OpenNap access code was accepted.");
        }
        catch (IOException error) when (error.Message == "OpenNap registration rejected.") { }

        var hits = await engine.SearchOpenNap(endpoint, "finder", "test-secret", "example", token);
        Require(hits is [{ Nick: "MultiTunnelDL" }] && hits[0].Hash == share.Hash && hits[0].Size == payload.Length &&
            hits[0].Category == ContentCategories.Documents,
            "Search provides its own release");
        var plural = await engine.SearchOpenNapServers("127.0.0.1:0;" + endpoint, "parallel", "test-secret", "example", token);
        Require(plural.Hits is [{ Server: var resolved }] && resolved == endpoint &&
            plural.UnavailableServers.SequenceEqual(["127.0.0.1:0"]), "Search avoidance if the server is missing");
        var download = await engine.DownloadOpenNap(endpoint, "receiver", "test-secret", hits[0], output, token);
        Require(download.FullHashVerified && (await File.ReadAllBytesAsync(output, token)).SequenceEqual(payload), "Dateitransfer");
        var uploadView = engine.OpenNapView();
        Require(uploadView is { ActiveUploads: 0, RecentUploads: [{ Outcome: "full-file-sent", Offset: 0, VerifiedBlocks: 1 } receipt] } &&
            uploadView.UploadedBytes == payload.Length && receipt.BytesSent == payload.Length && receipt.Md5 == share.Hash,
            "Own upload statistics and area documents");
        Require(engine.ChangeOpenNapUploadOptions(new(1, 512)).UploadOptions == new OpenNapUploadOptions(1, 512),
            "Upload limit and number of seats without restart");
        var local = engine.SearchSources().Single(source => source.Network == "OpenNap");
        var combined = await engine.SearchSelectedSources("example", [local.Id.ToUpperInvariant(), "service:unavailable"], token);
        Require(combined.Hits is [{ Kind: "opennap", OpenNapPeer.ListenerId: { } id }] && id == local.Revision && combined.Errors.Length == 1,
            "Own OpenNap source despite failure of another search source");
        var ownHit = combined.Hits[0].OpenNapPeer!;
        string sha256 = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(payload));
        var intake = new OpenNapDownloadInput(ownHit, Path.Combine(directory, "received-via-search.txt"), RequireFullHash: true, ExpectedSha256: sha256);
        var preview = engine.PreviewOpenNapDownload(intake);
        try
        {
            await engine.DownloadSelectedOpenNap(intake with { ExpectedRevision = preview.Revision,
                Destination = Path.Combine(directory, "changed-opennap-target.txt") }, token);
            throw new InvalidOperationException("An OpenNap preview was used for a different output.");
        }
        catch (OpenNapDownloadChangedException) { }
        Require(engine.OpenNapDownloads(new(preview.Revision)).Total == 0, "A stale approval never started a transfer.");
        var retrieved = await engine.DownloadSelectedOpenNap(intake with { ExpectedRevision = preview.Revision }, token);
        Require(retrieved is { FullHashVerified: true, ExpectedSha256Verified: true, Route.Id: "local" } &&
            retrieved.Sha256 == sha256 && File.ReadAllBytes(retrieved.File).SequenceEqual(payload),
            "Checked file transfer from multi-source search");
        var accepted = engine.OpenNapDownloads(new(preview.Revision)).Items.Single();
        Require(retrieved.ReceiptId == accepted.Id && accepted is { Outcome: "saved", ExpectedSha256Verified: true, Route.Id: "local" } &&
            accepted.WrittenBytes == payload.Length && accepted.Sha256 == sha256 && engine.OpenNapDownloadReport(accepted.Id) == accepted,
            "The saved receipt matches the reviewed route, file and verified bytes.");
        var conflicting = intake with { Destination = Path.Combine(directory, "wrong-sha256.txt"), ExpectedSha256 = new string('0', 64) };
        var conflictingPreview = engine.PreviewOpenNapDownload(conflicting);
        try
        {
            await engine.DownloadSelectedOpenNap(conflicting with { ExpectedRevision = conflictingPreview.Revision }, token);
            throw new InvalidOperationException("The bad SHA-256 was accepted.");
        }
        catch (OpenNapChecksumException error) when (error.Algorithm == "sha256") { }
        var rejected = engine.OpenNapDownloads(new(conflictingPreview.Revision)).Items.Single();
        Require(rejected is { Outcome: "checksum-rejected", RejectedAlgorithm: "sha256" } && rejected.RejectedDigest == sha256 &&
            rejected.WrittenBytes == payload.Length && !File.Exists(conflicting.Destination),
            "A rejected checksum has a receipt and never installs the temporary bytes.");
        try
        {
            await engine.DownloadSelectedOpenNap(new(ownHit with { ListenerId = Guid.NewGuid().ToString("N") },
                Path.Combine(directory, "stale-opennap-hit.txt")), token);
            throw new InvalidOperationException("A download from a prior server instance was accepted.");
        }
        catch (IOException error) when (error.Message.Contains("Restarted", StringComparison.Ordinal)) { }

        var pinnedRun = engine.StartSearchRun(new("example", Sources: [local.Id]));
        while (engine.SearchRuns().Single(run => run.Id == pinnedRun.Id).FinishedAt is null) await Task.Delay(10, token);
        var pinned = engine.SearchRunResults(pinnedRun.Id);
        Require(pinned.Hits is [{ OpenNapPeer.ListenerId: not null }], "A search run retains the exact own-listener hit.");
        var picked = new SearchRunLegacyInput(pinnedRun.Id, pinned.Run.Revision, 0, Path.Combine(directory, "pinned-opennap.txt"),
            Sha256: sha256, RequireFullHash: true);
        var pinnedPreview = engine.PlanSearchRunLegacy(picked);
        string otherTarget = Path.Combine(directory, "changed-pinned-target.txt");
        try
        {
            await engine.DownloadSearchRunLegacy(picked with { Destination = otherTarget, ExpectedRevision = pinnedPreview.Revision }, token);
            throw new InvalidOperationException("A pinned legacy review accepted a changed local target.");
        }
        catch (SearchRunLegacyChangedException) { }
        Require(!File.Exists(otherTarget), "A changed search selection does not write a destination.");
        var pinnedTransfer = await engine.DownloadSearchRunLegacy(picked with { ExpectedRevision = pinnedPreview.Revision }, token);
        Require(pinnedTransfer.Origin == pinnedPreview.Origin && pinnedTransfer is { OpenNap: { ReceiptId: not null, ExpectedSha256Verified: true } } &&
            engine.OpenNapDownloadReport(pinnedTransfer.OpenNap.ReceiptId).SearchOrigin == pinnedPreview.Origin,
            "The reviewed source index and search revision survive in the persisted OpenNap evidence.");

        await using var alice = await OpenNapClient.Loopback(address, token);
        await using var bob = await OpenNapClient.Loopback(address, token);
        await OpenNapClient.Login(alice, "alice", "test-secret", token);
        await OpenNapClient.Login(bob, "bob", "test-secret", token);
        await OpenNapWire.Write(alice, 400, "#revival", token);
        await Await(alice, 409);
        await OpenNapWire.Write(bob, 400, "#revival", token);
        await Await(bob, 409);
        await OpenNapWire.Write(alice, 402, "#revival hallo von Alice", token);
        Require((await Await(bob, 403)).Body == "#revival alice hallo von Alice", "Raumnachricht");

        var delivery = await engine.SendOpenNapRoomMessage(endpoint, "single-sender", "test-secret", "#revival", "One-off message", token);
        Require(delivery is { State: "server-echo", EchoedAt: not null } &&
            (await Await(bob, 403)).Body == "#revival single-sender Einmalige Nachricht", "Server echo and reception of the individual message");

        var secondPath = Path.Combine(directory, "second-upload.txt");
        await File.WriteAllTextAsync(secondPath, "second selected file", token);
        var second = await engine.OpenNapShareFile(secondPath, token);
        await OpenNapWire.Write(alice, 203, $"MultiTunnelDL {OpenNapWire.Quote(share.Name)}", token);
        await Await(alice, 204);
        await OpenNapWire.Write(alice, 203, $"MultiTunnelDL {OpenNapWire.Quote(second.Name)}", token);
        Require(OpenNapWire.Fields((await Await(alice, 620)).Body).Last() == "1", "An additional place is rejected with the current limit");
        Require(engine.OpenNapView() is { UploadLimitRejections: 1, ReservedUploads: [{ User: "alice" } reservation] } &&
            reservation.File == share.Name && reservation.Id.Length == 32, "User, file and reservation are visible in the local status");
        string reservationId = engine.OpenNapView()!.ReservedUploads.Single().Id;
        await OpenNapWire.Write(alice, 203, $"MultiTunnelDL {OpenNapWire.Quote(share.Name)}", token);
        await Await(alice, 204);
        Require(engine.OpenNapView()!.ReservedUploads.Single().Id == reservationId,
            "The same order uses its existing reservation");
        Require(engine.CancelOpenNapReservation(reservationId) && !engine.CancelOpenNapReservation(reservationId) &&
            engine.OpenNapUpload(reservationId) is { Outcome: "operator-cancelled", BytesSent: 0, User: "alice" },
            "A chosen waiting place is cancelled and retains its receipt.");
        await OpenNapWire.Write(alice, 203, $"MultiTunnelDL {OpenNapWire.Quote(second.Name)}", token);
        await Await(alice, 204);
        Require(engine.OpenNapView()!.ReservedUploads is [{ File: "second-upload.txt" }], "The vacant space can be re-occupied.");
        Require(engine.OpenNapRemoveFile(second.Name), "Remove second test release");
        await OpenNapWire.Write(alice, 203, $"MultiTunnelDL {OpenNapWire.Quote(share.Name)}", token);
        await Await(alice, 204);
        reservationId = engine.OpenNapView()!.ReservedUploads.Single().Id;

        await OpenNapWire.Write(alice, 100, "\"external track.mp3\" 1234dead 570 128 44100 30", token);
        await OpenNapWire.Write(alice, 214, "", token);
        await Await(alice, 214);
        var peerHits = await OpenNapClient.Search(bob, "external", token);
        Require(peerHits is [{ Nick: "alice", Category: ContentCategories.Music }], "File entry and category of a connected client");
        await OpenNapWire.Write(bob, 203, "alice \"external track.mp3\"", token);
        var reply = OpenNapWire.Fields((await Await(bob, 204)).Body);
        Require(reply.Length >= 5 && reply[2] == "0", "Port-0 source remains recognizable as a push source");

        await using var callback = await OpenNapClient.Loopback(address, token);
        await OpenNapWire.Write(callback, 2, "callback test-secret 65520 \"Fixture\" 5", token);
        await Await(callback, 3);
        await OpenNapWire.Write(callback, 500, "alice \"external track.mp3\"", token);
        var push = OpenNapWire.Fields((await Await(alice, 501)).Body);
        Require(push is ["callback", _, "65520", "external track.mp3", "1234dead", _], "Push switching");
        var torrent = await engine.CreateOpenNapTorrent(share.Name, Path.Combine(directory, "bridge.torrent"), token);
        Require(torrent.Files == 1 && torrent.Bytes == payload.Length && File.Exists(torrent.Path), "Torrent for the same release");
        string catalog = await File.ReadAllTextAsync(engine.ExportConnectionCatalog(Path.Combine(directory, "catalog.tsv")), token);
        Require(catalog.Contains("Own search and chat server", StringComparison.Ordinal) &&
            catalog.Contains("Kad2", StringComparison.Ordinal) && catalog.Contains("BitTorrent Mainline DHT", StringComparison.Ordinal) &&
            !catalog.Contains("test-secret", StringComparison.Ordinal), "Common catalogue without access code");
        Require(engine.ConnectionSources().Any(row => row.Address == "profile-gateway.example.invalid") &&
            !catalog.Contains("profile-gateway.example.invalid", StringComparison.Ordinal) &&
            !catalog.Contains("Private catalogue test", StringComparison.Ordinal) &&
            !catalog.Contains("203.0.113.44", StringComparison.Ordinal) &&
            catalog.Contains("Own search and chat server local or private endpoint", StringComparison.Ordinal),
            "Export filters profile endpoint, route name, exit and own bind address");

        string alteredPath = Path.Combine(directory, "opennap-altered.bin");
        await File.WriteAllBytesAsync(alteredPath, payload, token);
        var beforeAlteration = File.GetLastWriteTimeUtc(alteredPath);
        var alteredShare = await engine.OpenNapShareFile(alteredPath, token);
        var alteredHit = (await engine.SearchOpenNap(endpoint, "changed-search", "test-secret", "opennap-altered", token)).Single();
        var alteredBytes = payload.ToArray();
        alteredBytes[^1] ^= 1;
        await File.WriteAllBytesAsync(alteredPath, alteredBytes, token);
        File.SetLastWriteTimeUtc(alteredPath, beforeAlteration);
        string wrongOutput = Path.Combine(directory, "opennap-should-not-exist.bin");
        try
        {
            await engine.DownloadOpenNap(endpoint, "changed-fetch", "test-secret", alteredHit, wrongOutput, token);
            throw new InvalidOperationException("An altered share with the same size and write time sent a changed block.");
        }
        catch (IOException) { }
        while (!engine.OpenNapUploads().Items.Any(item => item.User == "changed-fetch")) await Task.Delay(10, token);
        Require(engine.OpenNapUploads().Items.First(item => item.User == "changed-fetch") is
            { Outcome: "file-changed", RejectedBlockOffset: 0, VerifiedBlocks: 0, BytesSent: 0, AcceptedAt: null } &&
            !File.Exists(wrongOutput), "Content verification before sending a modified block");
        Require(engine.OpenNapRemoveFile(alteredShare.Name), "Remove test release");

        Require(engine.OpenNapRemoveFile(share.Name), "Withdrawal of the release");
        Require((await engine.SearchOpenNap(endpoint, "after", "test-secret", "example", token)).Length == 0, "Removed hit");
        string slowPath = Path.Combine(directory, "slow-fixture.bin");
        await File.WriteAllBytesAsync(slowPath, new byte[48 * 1024], token);
        var slow = await engine.OpenNapShareFile(slowPath, token);
        engine.ChangeOpenNapUploadOptions(new(1, 1));
        await using (var firstData = await ClaimSlow(alice, "alice"))
        await using (var secondData = await ClaimSlow(bob, "bob"))
        {
            var active = engine.OpenNapView()!.Transfers;
            var first = active.Single(transfer => transfer.User == "alice");
            var secondActive = active.Single(transfer => transfer.User == "bob");
            Require(engine.StopOpenNapUpload(first.Id) && !engine.StopOpenNapUpload(first.Id),
                "Stop the selected active upload");
            Require(engine.OpenNapView()!.Transfers.Any(transfer => transfer.Id == secondActive.Id && transfer.StopReason is null),
                "The second user remains unaffected");
            Require(engine.OpenNapRemoveFile(slow.Name), "Remove the release during the second upload");
            while (engine.OpenNapUploads().Items.Count(item => item.Id == first.Id || item.Id == secondActive.Id) < 2)
                await Task.Delay(15, token);
            Require(engine.OpenNapUpload(first.Id).Outcome == "operator-stopped" &&
                engine.OpenNapUpload(secondActive.Id).Outcome == "revoked", "Both abortions keep their own reason");
        }
        Require(await engine.OpenNapStop(), "Ordered ending with connected clients");
        Require(Engine.SavedOpenNapDownloadReport(accepted.Id) == accepted && Engine.SavedOpenNapDownloadReport(rejected.Id) == rejected,
            "Both download receipts remain available after the OpenNap listener has stopped.");

        async Task<Stream> ClaimSlow(Stream index, string nick)
        {
            await OpenNapWire.Write(index, 203, $"MultiTunnelDL {OpenNapWire.Quote(slow.Name)}", token);
            await Await(index, 204);
            var wire = await OpenNapClient.Loopback(new IPEndPoint(IPAddress.Loopback, server.DataPort), token);
            try
            {
                byte[] marker = new byte[1];
                await wire.ReadExactlyAsync(marker, token);
                Require(marker[0] == (byte)'1', "OpenNap data connection is ready");
                await wire.WriteAsync("GET"u8.ToArray(), token);
                await wire.WriteAsync(System.Text.Encoding.Latin1.GetBytes($"{nick} {OpenNapWire.Quote(slow.Name)} 0"), token);
                byte[] size = new byte[OpenNapWire.Number(slow.Size).Length];
                await wire.ReadExactlyAsync(size, token);
                Require(System.Text.Encoding.ASCII.GetString(size) == OpenNapWire.Number(slow.Size), "Data location active");
                return wire;
            }
            catch { await wire.DisposeAsync(); throw; }
        }
        Require(engine.OpenNapView() is null && Engine.SavedOpenNapUploads().Items.Any(item =>
            item.User == "receiver" && item.Outcome == "full-file-sent" && item.BytesSent == payload.Length &&
            item.RequestedAt is not null && item.AcceptedAt is not null && item.Id is not null), "Upload history remains readable after the server ends");
        Require(engine.OpenNapUpload(reservationId) is { Outcome: "revoked", User: "alice", BytesSent: 0, AcceptedAt: null } &&
            Engine.SavedOpenNapUpload(reservationId).Id == reservationId,
            "A withdrawn release remains visible even without a data connection under the same reservation identifier");
        var query = new OpenNapUploadQuery(User: "RECEIVER", Outcome: "full-file-sent");
        var filtered = Engine.QuerySavedOpenNapUploads(query);
        Require(filtered is { Total: > 0, Revision.Length: 64 } &&
            filtered.Items.All(item => item is { User: "receiver", Outcome: "full-file-sent" }) &&
            Engine.QuerySavedOpenNapUploads(query with { ExpectedRevision = filtered.Revision }).Revision == filtered.Revision,
            "OpenNap filter and version remain readable after the end of the server");
        var changed = filtered.Items.Append(filtered.Items[0] with { Id = Guid.NewGuid().ToString("N") }).ToList();
        var reviewed = Engine.QueryOpenNapUploads(filtered.Items.ToList(), query, failed: false);
        try
        {
            Engine.QueryOpenNapUploads(changed, query with { ExpectedRevision = reviewed.Revision }, failed: false);
            throw new InvalidOperationException("A changed course provided a page with the old version.");
        }
        catch (OpenNapUploadHistoryChangedException) { }
        Console.WriteLine("OpenNap login, indexed and external shares, byte-verified GET, two-client chat, Torrent bridge and TSV export passed.");

        async Task<OpenNapWire.Frame> Await(Stream stream, ushort code)
        {
            while (true)
            {
                var frame = await OpenNapWire.Read(stream, token);
                if (frame.Code == code) return frame;
            }
        }

        static void Require(bool ok, string operation)
        {
            if (!ok) throw new InvalidOperationException("OpenNap test failed: " + operation);
        }
    }
}
