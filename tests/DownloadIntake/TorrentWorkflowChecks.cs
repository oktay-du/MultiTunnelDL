using System.Security.Cryptography;
using System.Net;
using MultiTunnelDL.Core;

internal static class TorrentWorkflowChecks
{
    internal static async Task Run(string directory)
    {
        var source = Directory.CreateDirectory(Path.Combine(directory, "source"));
        var first = Enumerable.Range(0, 200000).Select(value => (byte)value).ToArray();
        var second = Enumerable.Repeat((byte)17, 90000).ToArray();
        await File.WriteAllBytesAsync(Path.Combine(source.FullName, "file-a"), first);
        await File.WriteAllBytesAsync(Path.Combine(source.FullName, "file-b"), second);
        var output = Path.Combine(directory, "sample.torrent");
        var created = await Engine.CreateTorrent(source.FullName, output, ["udp://tracker.example.org:6969"], true, default);
        var data = await File.ReadAllBytesAsync(output);
        var meta = Bencode.Parse(data).Map["info"];
        var expected = SHA1.HashData(first.Concat(second).Take(262144).ToArray())
            .Concat(SHA1.HashData(second[^27856..])).ToArray();
        Check(created.Files == 2 && created.Bytes == 290000 && meta.Map["private"].Number == 1 &&
            meta.Map["pieces"].Bytes.Span.SequenceEqual(expected), "Torrent pieces cross a file boundary");
        Check(Torrent.LocalMetadata(data).Length == 290000, "Generated torrent can be imported");

        byte[] hash = Enumerable.Repeat((byte)0xff, 20).ToArray();
        byte[] reply = [.. "d5:filesd20:"u8, .. hash, .. "d8:completei42e10:downloadedi900e10:incompletei3eeee"u8];
        Check(Torrent.ReadTrackerScrape(reply, hash) == new TorrentSwarmCounts(42, 3, 900), "Scrape preserves binary hash keys");
        var uri = Torrent.TrackerScrapeUri(new("https://tracker.example.org/path/announce.php?key=fixture"), hash);
        Check(uri.AbsolutePath == "/path/scrape.php" && uri.Query.StartsWith("?key=fixture&info_hash=%FF"), "Scrape stays on the same tracker");
        byte[] v6 = IPAddress.Parse("2606:4700:4700::1111").GetAddressBytes();
        byte[] pex = [20, 2, .. "d5:added12:"u8, 8, 8, 8, 8, 0x1a, 0xe1, 127, 0, 0, 1, 0x1a, 0xe1,
            .. "7:added.f2:"u8, 0, 0, .. "6:added618:"u8, .. v6, 0x1a, 0xe1, .. "e"u8];
        Check(Torrent.ReadPeerExchange(pex).SequenceEqual([new(IPAddress.Parse("8.8.8.8"), 6881), new(new IPAddress(v6), 6881)]),
            "PEX accepts compact IPv4 and IPv6 and discards local targets.");
        Check(Torrent.ReadPeerExchange([20, 2, .. "d1:"u8, 255, .. "0:e"u8]).Length == 0 &&
            Torrent.ReadPeerExchange([20, 2, .. "d5:added7:garbagee"u8]).Length == 0,
            "Malformed PEX frames are ignored.");

        var publicTorrent = Path.Combine(directory, "seed-target.torrent");
        await Engine.CreateTorrent(source.FullName, publicTorrent, [], false, default);
        string seedId;
        await using (var engine = new Engine(false, allowLocalTestProxy: false, offlineFixture: true))
        {
            Check(engine.TorrentSearchProviders().Count(provider => provider.Enabled) == 3, "Default search providers");
            engine.SetTorrentSearchProvider("ubuntu", false);
            var legacy = engine.ImportClassicSearchEngine("Fixture|https://example.org/find?q=%s");
            engine.SetTorrentSearchProvider("btsearch:" + legacy.Name, false);
            Check(engine.TorrentSearchProviders().Any(provider => provider.Name == "Fixture" && !provider.Enabled), "BTSearch pref");
            var settings = engine.GetSettings();
            Check(settings.TorrentAutoSeedMinutes == 0, "New installations opt into automatic seeding");
            settings.TorrentAutoSeedMinutes = 30;
            settings.TorrentAutoSeedUploadKiB = 64;
            settings.TorrentAutoSeedRatioPercent = 125;
            settings.TorrentPeerExchange = true;
            engine.Configure(settings);
            await engine.AddTorrentFiles([publicTorrent]);
            seedId = engine.ListTasks().Single(job => job.Protocol == "torrent").Id;
            Check(engine.ConfigureTorrentSeeding(seedId, 20, 128, 150) is { Minutes: 20, UploadKiB: 128, RatioPercent: 150 },
                "The ratio is configurable on a queued public torrent.");
            Check(engine.ConfigureTorrentSeeding(seedId, 20, 256).RatioPercent == 150,
                "Existing callers can still change speed without clearing the ratio.");
        }
        await using var reopened = new Engine(false, allowLocalTestProxy: false, offlineFixture: true);
        Check(reopened.TorrentSearchProviders().Count(provider => provider.Enabled) == 2, "Preferences persist after reopening");
        Check(reopened.GetSettings() is { TorrentAutoSeedMinutes: 30, TorrentAutoSeedUploadKiB: 64, TorrentAutoSeedRatioPercent: 125,
            TorrentPeerExchange: true },
            "Seeding preferences persist after reopening");
        Check(reopened.TorrentSeeding(seedId) is { Minutes: 20, UploadKiB: 256, RatioPercent: 150 },
            "The public torrent seeding goal is persisted.");
        Check(Engine.UploadTargetBytes(10001, 125) == 12502 && Engine.UploadTargetBytes(10001, 0) is null,
            "The byte cutoff rounds up and zero disables ratio stopping.");
    }

    private static void Check(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException(message);
    }
}
