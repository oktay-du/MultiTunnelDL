using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using MultiTunnelDL.Core;

internal static partial class I2pSeedFixtureChecks
{
    internal static Task RunSeedReceiptLifecycle(string folder) =>
        NzbLoopbackOfflineChecks.WithEmptyStorage(folder, CheckLifecycle);

    private static async Task CheckLifecycle(string folder)
    {
        string file = Path.Combine(folder, "i2p-receipt-source.bin");
        string metainfo = Path.Combine(folder, "i2p-receipt-source.torrent");
        if (Path.Exists(file) || Path.Exists(metainfo))
            throw new IOException("The I2P receipt fixture needs free file names.");
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(85));
        var token = deadline.Token;
        byte[] data = SeedData();
        var (raw, info, _, _) = Metadata(data);
        byte[] hash = SHA256.HashData(info)[..20];
        using var durationLink = new MemoryDuplex();
        using var ratioLink = new MemoryDuplex();
        using var manualLink = new MemoryDuplex();
        using var changedLink = new MemoryDuplex();
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var durationSam = new MemorySeedSession(hash);
        using var ratioSam = new MemorySeedSession(hash);
        using var manualSam = new MemorySeedSession(hash);
        using var changedSam = new MemorySeedSession(hash, release.Task);
        var sessions = new ConcurrentQueue<MemorySeedSession>([durationSam, ratioSam, manualSam, changedSam]);
        const string completedId = "i2p-receipt-completed";
        try
        {
            await File.WriteAllBytesAsync(file, data, token);
            await File.WriteAllBytesAsync(metainfo, raw, token);
            var settings = new I2pSettings(TorrentEnabled: true, SamPort: 7656);
            Storage.Save(new State
            {
                I2p = settings,
                Jobs = [new(completedId, "Completed I2P fixture", "bittorrent.i2p")
                {
                    Kind = Engine.I2pTorrentKind, Status = "Finished", File = file, TorrentData = Convert.ToBase64String(raw)
                }]
            });
            await durationSam.Deliver(durationLink.Server, token);
            await ratioSam.Deliver(ratioLink.Server, token);
            await manualSam.Deliver(manualLink.Server, token);
            await changedSam.Deliver(changedLink.Server, token);

            await using (var engine = new Engine(false, allowLocalTestProxy: false, offlineFixture: true,
                i2pSeedFixture: (port, udpPort, bootstrap, ct) =>
                {
                    ct.ThrowIfCancellationRequested();
                    if (port != settings.SamPort || udpPort is not null || bootstrap.Length != 0 || !sessions.TryDequeue(out var session))
                        throw new InvalidOperationException("The seed opened an unexpected route.");
                    return Task.FromResult<II2pSeedSession>(session);
                }))
            {
                try
                {
                    string durationId = await engine.SeedLocalI2pTorrent(metainfo, file, 1, 8192, token);
                    await WaitForAnnouncement(engine, durationId, token);

                    int ratioBytes = checked((int)Engine.UploadTargetBytes(data.LongLength, 1)!.Value);
                    engine.ConfigureI2pTorrentSeeding(completedId, 3, 8192, ratioPercent: 1);
                    await WaitForAnnouncement(engine, completedId, token);
                    await SendIdentity(ratioLink.Client);
                    await ratioLink.Client.WriteAsync(Handshake(2, supportsExtensions: false, hash), token);
                    await ReadHandshake(ratioLink.Client, hash, token);
                    await SendFrame(ratioLink.Client, [2], token);
                    if (await ReadFrame(ratioLink.Client, token) is not [1])
                        throw new IOException("The simulated ratio peer was not unchoked.");
                    var block = await ReadBlock(ratioLink.Client, 0, 0, ratioBytes, token);
                    if (!block.AsSpan().SequenceEqual(data.AsSpan(0, ratioBytes)))
                        throw new IOException("The ratio test did not receive the verified source bytes.");
                    var ratio = await WaitForReceipt(engine, completedId, token);
                    if (ratio.Local || ratio.Run is not { Outcome: "ratio-reached", ConfirmedHandshakes: 1, DurationLimitMinutes: 3,
                        Trackers: [{ StopCode: "confirmed" }], LocalVerification: { Outcome: "verified", CheckedPieces: 3 } } ||
                        ratio.Run.UploadTargetBytes != ratioBytes || ratio.Run.Uploaded != ratioBytes ||
                        engine.I2pTorrentSeeding(completedId) is not { Running: false, I2pLastRunSaved: true, I2pLastRun.Outcome: "ratio-reached" })
                        throw new IOException("The engine did not retain the ratio completion and upload accounting.");

                    string manualId = await engine.SeedLocalI2pTorrent(metainfo, file, 3, 8192, token);
                    await WaitForAnnouncement(engine, manualId, token);
                    if (!engine.StopLocalI2pTorrentSeed(manualId))
                        throw new IOException("The active local seed did not stop on request.");
                    var manual = await WaitForReceipt(engine, manualId, token);
                    if (!manual.Local || manual.Run is not { Outcome: "manual-stop", Uploaded: 0,
                        Trackers: [{ StopCode: "confirmed" }] })
                        throw new IOException("Manual stop lost its distinct outcome or tracker withdrawal.");
                    Console.WriteLine($"I2P receipts: ratio reached after {ratioBytes} verified bytes, manual stop recorded. Waiting for the one-minute seed.");

                    var duration = await WaitForReceipt(engine, durationId, token);
                    if (duration.Run is not { Outcome: "duration-reached", ListeningSince: { } listening,
                        Uploaded: 0, DurationLimitMinutes: 1, Trackers: [{ StopCode: "confirmed" }] } ||
                        duration.Run.FinishedAt - listening < TimeSpan.FromSeconds(59))
                        throw new IOException($"The configured timer did not persist the regular duration outcome ({duration.Run.Outcome}).");

                    string changedId = await engine.SeedLocalI2pTorrent(metainfo, file, 3, 8192, token);
                    await WaitForAnnouncement(engine, changedId, token);
                    engine.SaveI2pSettings(settings with { SamPort = settings.SamPort + 1 });
                    await changedSam.ListenCancelled.Task.WaitAsync(token);
                    engine.SaveI2pSettings(settings);
                    release.TrySetResult();
                    var changed = await WaitForReceipt(engine, changedId, token);
                    if (changed.Run is not { Outcome: "route-changed", Transport.SamPort: 7656,
                        Trackers: [{ StopCode: "route-unavailable" }] } ||
                        changedSam.Announcements.ToArray() is not [("started", 0)])
                        throw new IOException("Restoring the route removed the route-change outcome or allowed an obsolete tracker request.");
                    if (!sessions.IsEmpty) throw new IOException("A simulated SAM session was not used.");
                }
                finally { release.TrySetResult(); }
            }

            await using var reopened = new Engine(false, allowLocalTestProxy: false, offlineFixture: true);
            var all = reopened.I2pSeedHistory();
            var local = reopened.QueryI2pSeedHistory(new(Origin: "local", Limit: 1));
            var page = reopened.QueryI2pSeedHistory(new(Origin: "local", Offset: 1, Limit: 1, ExpectedRevision: local.Revision));
            if (all is not { Total: 4, HistoryWriteFailed: false } ||
                local is not { Total: 3, NextOffset: 1, Revision.Length: 64 } ||
                page is not { Total: 3, NextOffset: 2 } || local.Items[0].Id == page.Items[0].Id ||
                all.Items.Any(item => reopened.I2pSeedReceipt(item.Id).Run is not { LocalVerification.Outcome: "verified" }) ||
                Engine.GetSavedI2pTorrentSeeding(completedId).I2pLastRun is not { Outcome: "ratio-reached" })
                throw new IOException("The I2P run receipts or their filtered pages did not reopen as saved.");
            try
            {
                reopened.QueryI2pSeedHistory(new(Origin: "download", ExpectedRevision: local.Revision));
                throw new InvalidOperationException("A different history filter accepted the previous revision.");
            }
            catch (I2pSeedHistoryChangedException) { }
            Console.WriteLine("I2P receipts: the one-minute duration completed; four run receipts and their filtered pages reopened from disk.");
        }
        finally
        {
            File.Delete(metainfo);
            File.Delete(file);
        }

        Task SendIdentity(Stream stream) => stream.WriteAsync(Encoding.ASCII.GetBytes(EncodeDestination(2) + "\n"), token).AsTask();
    }

    private static async Task WaitForAnnouncement(Engine engine, string id, CancellationToken token)
    {
        while (true)
        {
            var view = engine.I2pTorrentSeeding(id);
            if (view is { Running: true, I2pTrackers: [{ Code: "confirmed" }] }) return;
            if (!view.Running) throw new IOException("The simulated seed ended before its tracker confirmed the announcement.");
            await Task.Delay(TimeSpan.FromMilliseconds(15), token);
        }
    }

    private static async Task<I2pSeedHistoryEntry> WaitForReceipt(Engine engine, string id, CancellationToken token)
    {
        while (true)
        {
            if (engine.I2pSeedHistory(id, limit: 1) is { Items: [var item] }) return item;
            await Task.Delay(TimeSpan.FromMilliseconds(15), token);
        }
    }
}
