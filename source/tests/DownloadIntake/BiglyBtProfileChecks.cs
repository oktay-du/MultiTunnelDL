using System.Security.Cryptography;
using System.Text;
using MultiTunnelDL.Core;

internal static class BiglyBtProfileChecks
{
    internal static async Task ReadActiveProfileFromMemory(string folder)
    {
        const int pieceSize = 16384;
        byte[] leaves = [.. SHA256.HashData(new byte[pieceSize]), .. SHA256.HashData("end"u8)];
        byte[] piecesRoot = SHA256.HashData(leaves);
        const string fileName = "layered.bin";
        const string torrentName = "layered.torrent";
        const string savedTracker = "http://stored-tracker.i2p/announce";
        const string otherTracker = "https://companion-tracker.invalid/announce";
        var file = Dictionary(("length", Number(pieceSize + 3)), ("pieces root", Value(piecesRoot)));
        var info = Dictionary(("file tree", Dictionary((fileName, Dictionary(("", file))))),
            ("meta version", Number(2)), ("name", Value(fileName)), ("piece length", Number(pieceSize)));
        var hash = SHA256.HashData(info);
        var activePath = Path.Combine(folder, "active", Convert.ToHexString(hash) + ".dat");
        var torrentPath = Path.Combine(folder, "torrents", torrentName);
        var row = Bencode.Parse(Dictionary(("persistent", Number(1)), ("save_dir", Value(folder)),
            ("torrent", Value(torrentName)), ("torrent_hash", Value(hash))));
        var profile = new BiglyBtProfile.Profile(Path.Combine(folder, "downloads.config"), folder, [row], new string('0', 64));
        var attributes = Dictionary(("displayname", Value("Stored I2P torrent")), ("networks", List(Value("I2P"))),
            ("peersources", List(Value("DHT"))));
        byte[] layers = [(byte)'d', .. Value(piecesRoot), .. Value(leaves), (byte)'e'];
        var saved = Dictionary(("announce", Value(savedTracker)), ("attributes", attributes), ("info", info));
        var files = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase) { [activePath] = saved };
        using var timeLimit = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var incomplete = await Read();
        if (incomplete.View.Revision is not null || incomplete.Metainfo is not null)
            throw new InvalidOperationException("An active v2 profile with no available piece layers was accepted.");

        var differentInfo = Dictionary(("file tree", Dictionary((fileName, Dictionary(("", file))))),
            ("meta version", Number(2)), ("name", Value("different.bin")), ("piece length", Number(pieceSize)));
        files[torrentPath] = Dictionary(("announce", Value(otherTracker)), ("info", differentInfo), ("piece layers", layers));
        if ((await Read()).View.Revision is not null)
            throw new InvalidOperationException("Piece layers were accepted from an unrelated torrent.");

        files[torrentPath] = Dictionary(("announce", Value(otherTracker)), ("info", info), ("piece layers", layers));
        var merged = await Read();
        if (merged is not { I2pOnly: true, PreferV2: true, Metainfo: { } metainfo,
                View: { Revision.Length: 64, Name: "Stored I2P torrent", MetadataSource: "torrent-file",
                    ImportNetworks: ["i2p"], I2pDiscovery: "dht",
                    PeerSources: { Trackers: false, Dht: true, PeerExchange: false, Incoming: false } } } ||
            Torrent.InspectProfileMetainfo(metainfo, preferV2: true).Trackers is not [{ AbsoluteUri: savedTracker }])
            throw new InvalidOperationException("Hash-matched piece layers must preserve the active profile's I2P and peer-source policy.");
        files[activePath] = Dictionary(("announce", Value("http://changed-tracker.i2p/announce")), ("attributes", attributes), ("info", info));
        if ((await Read()).View.Revision == merged.View.Revision)
            throw new InvalidOperationException("Changing the active profile's tracker retained the old entry revision.");
        Console.WriteLine("BiglyBT active profile: incomplete and unrelated v2 piece layers rejected, matching layers preserve the I2P policy.");

        Task<BiglyBtProfile.Entry> Read() => BiglyBtProfile.ReadEntry(profile, 0, (path, token) =>
        {
            token.ThrowIfCancellationRequested();
            return Task.FromResult(files.GetValueOrDefault(path));
        }, timeLimit.Token);
    }

    internal static async Task RunFromExistingFolder(string directory)
    {
        const string metainfoName = "mtdl-profile-fixture.torrent";
        string profile = Path.Combine(directory, "downloads.config.bak");
        string metainfo = Path.Combine(directory, metainfoName);
        if (Path.Exists(profile) || Path.Exists(metainfo))
            throw new IOException("The BiglyBT profile fixture needs free file names.");

        byte[] info = Dictionary(("files", List(
                Dictionary(("length", Number(2)), ("path", List(Value("one.txt")))),
                Dictionary(("length", Number(2)), ("path", List(Value("two.txt")))))),
            ("name", Value("Example")), ("piece length", Number(16384)), ("pieces", Value(SHA1.HashData("test"u8))));
        byte[] hash = SHA1.HashData(info);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var token = timeout.Token;
        try
        {
            byte[] row = Dictionary(("displayname", Value("Import fixture")), ("networks", List(Value("Public"))),
                ("persistent", Number(1)), ("save_dir", Value(directory)), ("save_file", Value("Restored")),
                ("torrent", Value(metainfoName)), ("torrent_hash", Value(hash)));
            await File.WriteAllBytesAsync(profile, Dictionary(("downloads", List(row))), token);
            await File.WriteAllBytesAsync(metainfo,
                Dictionary(("announce", Value("https://first-tracker.invalid/announce")), ("info", info)), token);
            var page = await Engine.PreviewBiglyBtProfile(profile, 0, 1, token);
            var entry = page.Entries.Single();
            if (page.NextOffset is not null || entry is not { Revision.Length: 64, MetadataSource: "torrent-file",
                ImportNetwork: "public", SavedDestination: not null, TotalFiles: 2 } ||
                entry.MetadataPath != metainfo || entry.SavedDestination != Path.Combine(directory, "Restored"))
                throw new InvalidOperationException("The profile must use the matching metainfo beside the configuration.");

            var files = new BiglyBtProfileFileInput(profile, 0, page.ProfileRevision, entry.Revision,
                Offset: 1, Limit: 1, FileOverrides: [new(0, false)]);
            if (await Engine.PreviewBiglyBtProfileFiles(files, token) is not
                { Total: 2, Selected: 1, NextOffset: null, Files: [{ Index: 1, Selected: true, SavedSelected: true }] })
                throw new InvalidOperationException("The reviewed page did not carry the explicit selection across file pages.");

            BiglyBtProfileSelection[] chosen = [new(0, entry.Revision, FileOverrides: files.FileOverrides)];
            var selection = new BiglyBtProfileQueueInput(profile, chosen,
                UseSavedDestinations: true, ExpectedProfileRevision: page.ProfileRevision);
            var review = await Engine.ReviewBiglyBtProfileSelection(selection, token);
            if (review is not { Entries: [{ FileCount: 1, Network: "public" }], Issues: [] })
                throw new InvalidOperationException("The import preview did not preserve the reviewed selection.");

            await using var engine = new Engine(false, allowLocalTestProxy: false, offlineFixture: true);
            var draft = await engine.PrepareBiglyBtProfile(profile, chosen, true, token, page.ProfileRevision, review.Revision);
            if (draft.Downloads is not [{ Job.BiglyBtProfile: { Network: "public", FileName: "downloads.config.bak",
                UsedSavedDestination: true, FileOverrides: 1 } origin }] || origin.EntryRevision != entry.Revision)
                throw new InvalidOperationException("The intake draft lost the reviewed profile and file selection.");

            await File.WriteAllBytesAsync(metainfo,
                Dictionary(("announce", Value("https://other-tracker.invalid/announce")), ("info", info)), token);
            var current = await Engine.PreviewBiglyBtProfile(profile, 0, 1, token, page.ProfileRevision);
            if (current.Entries.Single().Revision == entry.Revision)
                throw new InvalidOperationException("Changing the metainfo tracker retained the previous entry revision.");
            try
            {
                await Engine.PreviewBiglyBtProfileFiles(files, token);
                throw new InvalidOperationException("The previous file preview accepted modified metainfo.");
            }
            catch (BiglyBtProfileEntryChangedException) { }
            Console.WriteLine("BiglyBT sibling metainfo, saved destination, file override and stale preview checks passed locally.");
        }
        finally
        {
            File.Delete(metainfo);
            File.Delete(profile);
        }
    }

    internal static async Task Run(string directory)
    {
        var profile = Path.Combine(directory, "biglybt");
        var active = Path.Combine(profile, "active");
        Directory.CreateDirectory(active);
        byte[] info = Dictionary(("files", List(
                Dictionary(("length", Number(2)), ("path", List(Value("one.txt")))),
                Dictionary(("length", Number(2)), ("path", List(Value("two.txt")))))),
            ("name", Value("Example")), ("piece length", Number(16384)), ("pieces", Value(SHA1.HashData("test"u8))));
        byte[] hash = SHA1.HashData(info);
        string state = Path.Combine(active, Convert.ToHexString(hash) + ".dat");
        string downloads = Path.Combine(profile, "downloads.config");
        await File.WriteAllBytesAsync(downloads, Dictionary(("downloads", List(Dictionary(
            ("file_priorities_c", Dictionary(("-1", Value("0")), ("0", Value("1")))), ("persistent", Number(1)),
            ("save_dir", Value(directory)), ("save_file", Value("Custom")), ("torrent_hash", Value(hash)))))));
        await WriteState("Public", "Example profile", allowed: ["Tracker", "DHT", "Incoming"], denied: ["Tracker"]);
        var preview = await Engine.PreviewBiglyBtProfile(downloads, 0, 10, CancellationToken.None);
        var entry = preview.Entries.Single();
        if (preview is not { NextOffset: null, EligibleEntriesOnPage: 1 })
            throw new InvalidOperationException("The final profile page must expose its count of eligible entries.");
        if (entry.Revision is null || entry.Category != "Documents" || entry.Name != "Example profile" ||
            entry.InfoHash != Convert.ToHexStringLower(hash) || entry.SelectedFiles != 1 || entry.TotalFiles != 2 ||
            entry.SavedDestination != Path.Combine(directory, "Custom") || entry.MetadataSource != "profile-state" ||
            entry.ImportNetwork != "public" || entry.PeerSources is not { Trackers: false, Dht: true, PeerExchange: false, Incoming: true })
            throw new Exception("The BiglyBT importer did not preserve the metadata, file choice, category or saved path.");
        var filesInput = new BiglyBtProfileFileInput(downloads, 0, preview.ProfileRevision, entry.Revision, Limit: 1);
        var firstFiles = await Engine.PreviewBiglyBtProfileFiles(filesInput, CancellationToken.None);
        var otherFiles = await Engine.PreviewBiglyBtProfileFiles(filesInput with { Offset = 1 }, CancellationToken.None);
        if (firstFiles is not { Total: 2, Selected: 1, NextOffset: 1, Files: [{ Index: 0, Selected: true }] } ||
            otherFiles is not { NextOffset: null, Files: [{ Index: 1, Selected: false }] })
            throw new InvalidOperationException("The selected and skipped files must be consistent across the reviewed profile pages.");
        BiglyBtProfileFileOverride[] overrides = [new(0, false), new(1, true)];
        var overridden = await Engine.PreviewBiglyBtProfileFiles(filesInput with { Offset = 1, FileOverrides = overrides }, CancellationToken.None);
        var modified = await BiglyBtProfile.Prepare(downloads, [new(0, entry.Revision, FileOverrides: overrides)],
            CancellationToken.None, preview.ProfileRevision);
        if (overridden is not { Selected: 1, Files: [{ Index: 1, Selected: true, SavedSelected: false }] } ||
            modified.Entries is not [{ Selection: [1], FileOverrides: 2 }] || modified.Issues.Length != 0)
            throw new InvalidOperationException("File overrides must follow the exact reviewed profile entry across pages and import.");
        var empty = await BiglyBtProfile.Prepare(downloads, [new(0, entry.Revision, FileOverrides: [new(0, false)])], CancellationToken.None);
        if (empty.Entries.Length != 0 || empty.Issues.Length != 1)
            throw new InvalidOperationException("A profile import with no selected files must be rejected.");
        var selection = new BiglyBtProfileQueueInput(downloads, [new(0, entry.Revision, FileOverrides: overrides)],
            UseSavedDestinations: true, ExpectedProfileRevision: preview.ProfileRevision);
        var chosen = await Engine.ReviewBiglyBtProfileSelection(selection, CancellationToken.None);
        if (chosen is not { Entries: [{ FileCount: 1, Network: "public", Folder: not null }], Issues: [] })
            throw new InvalidOperationException("The BiglyBT selection preview did not report its selected files and original folder.");
        try
        {
            await Engine.ReviewBiglyBtProfileSelection(selection with { UseSavedDestinations = false, ExpectedSelectionRevision = chosen.Revision }, default);
            throw new InvalidOperationException("A different output policy kept the same reviewed selection.");
        }
        catch (BiglyBtProfileSelectionChangedException) { }
        await WriteState("Public", "Changed profile");
        try
        {
            await Engine.PreviewBiglyBtProfileFiles(filesInput, CancellationToken.None);
            throw new InvalidOperationException("A changed entry accepted a request for its old file list.");
        }
        catch (BiglyBtProfileEntryChangedException) { }
        var changed = await BiglyBtProfile.Prepare(downloads, [new(0, entry.Revision)], CancellationToken.None);
        if (changed.Entries.Length != 0 || changed.Issues.Length != 1)
            throw new Exception("A modified profile entry was accepted with an old revision.");
        await WriteState("I2P", "I2P only");
        var overlay = (await Engine.PreviewBiglyBtProfile(downloads, 0, 10, CancellationToken.None)).Entries.Single();
        var dhtOnly = await BiglyBtProfile.Prepare(downloads, [new(0, overlay.Revision ?? "")], CancellationToken.None);
        if (overlay.Networks is not ["I2P"] || dhtOnly.Entries is not [{ I2pOnly: true }] ||
            !overlay.Detail.Contains("I2P-DHT", StringComparison.Ordinal))
            throw new Exception("The trackerless I2P profile did not preserve the explicit network and DHT scope.");

        const string tracker = "http://example.i2p/announce";
        await WriteState("Public", "Route conflict", tracker);
        var conflict = (await Engine.PreviewBiglyBtProfile(downloads, 0, 10, CancellationToken.None)).Entries.Single();
        if (conflict.Revision is not null)
            throw new Exception("The profile importer offered an overlay tracker for a public-only profile.");
        await WriteState("I2P", "I2P ready", tracker);
        var compatible = (await Engine.PreviewBiglyBtProfile(downloads, 0, 10, CancellationToken.None)).Entries.Single();
        var imported = await BiglyBtProfile.Prepare(downloads, [new(0, compatible.Revision ?? "")], CancellationToken.None);
        if (imported.Entries is not [{ I2pOnly: true, Metainfo: { } privateMetadata }] ||
            new Torrent.SeedSource(privateMetadata).Public)
            throw new Exception("The import failed to bind selected I2P-only content to the private overlay.");

        var denied = await BiglyBtProfile.Prepare(downloads, [new(0, compatible.Revision ?? "", "public")], CancellationToken.None);
        if (denied.Entries.Length != 0 || denied.Issues.Single().Reason.Contains("Importnetz", StringComparison.Ordinal) != true)
            throw new InvalidOperationException("An I2P-only profile cannot be queued as Public.");

        await WriteState("Public,I2P", "Both networks", tracker, secondary: "https://tracker.example/announce");
        var mixed = (await Engine.PreviewBiglyBtProfile(downloads, 0, 10, CancellationToken.None)).Entries.Single();
        var forcedOverlay = await BiglyBtProfile.Prepare(downloads, [new(0, mixed.Revision ?? "", "i2p")], CancellationToken.None);
        var forcedPublic = await BiglyBtProfile.Prepare(downloads, [new(0, mixed.Revision ?? "", "public")], CancellationToken.None);
        if (mixed is not { ImportNetworks: ["public", "i2p"], ImportNetwork: "public" } ||
            forcedOverlay.Entries is not [{ I2pOnly: true }] || forcedPublic.Entries is not [{ I2pOnly: false }])
            throw new InvalidOperationException("The selected ImportNetwork must come from the same reviewed profile revision.");

        byte[] single = "hybrid"u8.ToArray();
        var hybrid = Dictionary(("file tree", Dictionary(("hybrid.bin", Dictionary(("", Dictionary(
                ("length", Number(single.Length)), ("pieces root", Value(SHA256.HashData(single))))))))),
            ("length", Number(single.Length)), ("meta version", Number(2)), ("name", Value("hybrid.bin")),
            ("piece length", Number(16384)), ("pieces", Value(SHA1.HashData(single))));
        byte[] v2 = SHA256.HashData(hybrid);
        string hybridState = Path.Combine(active, Convert.ToHexString(v2[..20]) + ".dat");
        await File.WriteAllBytesAsync(hybridState, Dictionary(("info", hybrid),
            ("attributes", Dictionary(("networks", List(Value("I2P")))))));
        await File.WriteAllBytesAsync(downloads, Dictionary(("downloads", List(Dictionary(
            ("persistent", Number(1)), ("save_dir", Value(directory)), ("torrent_hash", Value(v2[..20])))))));
        var newer = await Engine.PreviewBiglyBtProfile(downloads, 0, 10, CancellationToken.None);
        if (newer.ProfileRevision == preview.ProfileRevision) throw new Exception("The changed profile retained its old page revision.");
        try
        {
            await Engine.PreviewBiglyBtProfile(downloads, 1, 10, CancellationToken.None, preview.ProfileRevision);
            throw new Exception("A new page was accepted under an old profile revision.");
        }
        catch (BiglyBtProfileRevisionException error) when (error.CurrentRevision == newer.ProfileRevision) { }
        var preferred = newer.Entries.Single();
        if (preferred.Revision is not { Length: 64 } preferredRevision)
            throw new InvalidOperationException($"The single-piece hybrid profile must be importable without stored piece layers: {preferred.Detail}");
        await using var engine = new Engine(false, allowLocalTestProxy: false, offlineFixture: true);
        var drafts = await engine.PrepareBiglyBtProfile(downloads, [new(0, preferredRevision)], false, CancellationToken.None);
        if (preferred.InfoHash != Convert.ToHexStringLower(v2) ||
            drafts.Downloads is not [{ Kind: Engine.I2pTorrentKind, Job.TorrentPreferV2: true } draft] ||
            draft.LocalTorrentFiles()?.InfoHash != Convert.ToHexString(v2) ||
            draft.Job.BiglyBtProfile is not { FileName: "downloads.config", EntryIndex: 0, Network: "i2p",
                MetadataSource: "profile-state", UsedSavedDestination: false } origin ||
            origin.ProfileRevision != newer.ProfileRevision || origin.EntryRevision != preferred.Revision)
            throw new Exception("A hybrid I2P profile must keep its v2 swarm selection from preview through intake.");

        await CheckV2MetainfoFallback();

        async Task CheckV2MetainfoFallback()
        {
            const int pieceSize = 16384;
            byte[] leaves = [.. SHA256.HashData(new byte[pieceSize]), .. SHA256.HashData("end"u8)];
            byte[] root = SHA256.HashData(leaves);
            var file = Dictionary(("length", Number(pieceSize + 3)), ("pieces root", Value(root)));
            var v2Info = Dictionary(("file tree", Dictionary(("layered.bin", Dictionary(("", file))))),
                ("meta version", Number(2)), ("name", Value("layered.bin")), ("piece length", Number(pieceSize)));
            var v2Hash = SHA256.HashData(v2Info);
            var torrentDirectory = Path.Combine(profile, "torrents");
            Directory.CreateDirectory(torrentDirectory);
            const string filename = "layered.torrent";
            const string savedTracker = "http://fixture.i2p/announce";
            await File.WriteAllBytesAsync(Path.Combine(active, Convert.ToHexString(v2Hash) + ".dat"), Dictionary(("info", v2Info),
                ("announce", Value(savedTracker)),
                ("attributes", Dictionary(("networks", List(Value("I2P"))),
                    ("peersources", List(Value("DHT")))))));
            await File.WriteAllBytesAsync(downloads, Dictionary(("downloads", List(Dictionary(
                ("persistent", Number(1)), ("save_dir", Value(directory)), ("torrent", Value(filename)), ("torrent_hash", Value(v2Hash)))))));
            var incomplete = (await Engine.PreviewBiglyBtProfile(downloads, 0, 10, CancellationToken.None)).Entries.Single();
            if (incomplete.Revision is not null)
                throw new InvalidOperationException("A multi-piece v2 torrent must not be imported without its piece layers.");
            await File.WriteAllBytesAsync(Path.Combine(torrentDirectory, filename), Dictionary(("info", v2Info),
                ("announce", Value("https://public.example/announce")),
                ("piece layers", [(byte)'d', .. Value(root), .. Value(leaves), (byte)'e'])));
            var preview = (await Engine.PreviewBiglyBtProfile(downloads, 0, 10, CancellationToken.None)).Entries.Single();
            var intake = await engine.PrepareBiglyBtProfile(downloads, [new(0, preview.Revision ?? "")], false, CancellationToken.None);
            if (preview.MetadataSource != "torrent-file" || preview.ImportNetwork != "i2p" || preview.NeedsI2pDht != true ||
                intake.Downloads is not [{ Job.TorrentPeerSources: { Trackers: false, Dht: true, PeerExchange: false, Incoming: false },
                    Job.TorrentData: { } data }] ||
                Torrent.InspectProfileMetainfo(Convert.FromBase64String(data), preferV2: true).Trackers is not [{ AbsoluteUri: savedTracker }])
                throw new Exception("A hash-matched torrent file must fill in missing v2 piece layers without dropping the profile peer-source rules.");
        }

        Task WriteState(string network, string name, string? announce = null, string[]? allowed = null, string[]? denied = null, string? secondary = null)
        {
            var attributes = new List<(string, byte[])>
            {
                ("category", Value("Documents")), ("displayname", Value(name)), ("networks", List(network.Split(',').Select(Value).ToArray()))
            };
            if (allowed is not null) attributes.Add(("peersources", List(allowed.Select(Value).ToArray())));
            if (denied is not null) attributes.Add(("peersourcesdenied", List(denied.Select(Value).ToArray())));
            var fields = new List<(string, byte[])> { ("info", info), ("attributes", Dictionary([.. attributes])) };
            if (announce is not null) fields.Add(("announce", Value(announce)));
            if (secondary is not null && announce is not null) fields.Add(("announce-list", List(List(Value(announce)), List(Value(secondary)))));
            return File.WriteAllBytesAsync(state, Dictionary([.. fields]));
        }
    }

    private static byte[] Value(string text) => Value(Encoding.UTF8.GetBytes(text));
    private static byte[] Value(byte[] bytes) => [.. Encoding.ASCII.GetBytes($"{bytes.Length}:"), .. bytes];
    private static byte[] Number(int number) => Encoding.ASCII.GetBytes($"i{number}e");
    private static byte[] List(params byte[][] items) => [(byte)'l', .. items.SelectMany(item => item), (byte)'e'];
    private static byte[] Dictionary(params (string Key, byte[] Value)[] fields) =>
        [(byte)'d', .. fields.OrderBy(field => field.Key, StringComparer.Ordinal)
            .SelectMany(field => Value(field.Key).Concat(field.Value)), (byte)'e'];
}
