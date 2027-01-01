using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using MultiTunnelDL.Core;

internal static partial class I2pSeedFixtureChecks
{
    private static void CheckHistory()
    {
        var started = new DateTimeOffset(2026, 12, 13, 16, 0, 0, TimeSpan.Zero);
        const string runId = "801fc61ed7624c668b83a218f77389dc";
        const string evictedId = "ffe8191ed7624c668b83a218f7738900";
        var previous = new I2pSeedRunReceipt(started, started.AddMinutes(1), "finished", "Previous", null, 12, 1, null, null, []);
        var current = previous with
        {
            RunId = runId, FinishedAt = started.AddMinutes(2), SamPort = 7656,
            DhtRounds = [new("confirmed", Confirmed: 1, At: started.AddMinutes(1))
            { Announcements = [new("fixture.b32.i2p", 6001, true, true, "confirmed", TimeSpan.FromMilliseconds(25), started.AddMinutes(1))] }]
        };
        var state = new State
        {
            I2pSeedHistory = [new(runId, "local-seed-fixture", "Fixture", true, current)],
            Jobs = [new("download-fixture", "Example", "") { Kind = Engine.I2pTorrentKind, I2pLastSeedRun = previous },
                new("evicted-fixture", "Evicted", "") { Kind = Engine.I2pTorrentKind, I2pLastSeedRun = previous with { RunId = evictedId } }]
        };
        var page = Engine.ReadI2pSeedHistory(state, null, 0, 1, false);
        if (page is not { Total: 2, Items: [{ Id: runId, Run.DhtRounds: [{ Code: "confirmed" }] }] } ||
            Engine.ReadI2pSeedHistory(state, "download-fixture", 0, 1, false).Items is not [{ Id: "previous-download-fixture" }])
            throw new InvalidOperationException("The I2P seeding history must expose local runs and legacy receipts without duplication.");
        var next = Engine.ReadI2pSeedHistory(state, new(Offset: 1, Limit: 1, ExpectedRevision: page.Revision), false);
        if (page.NextOffset != 1 || next.Items is not [{ Id: "previous-download-fixture" }] ||
            Engine.ReadI2pSeedHistory(state, new(Origin: "local", Outcome: "finished"), false).Total != 1)
            throw new InvalidOperationException("Pinned history pagination must preserve origin and outcome filters.");
        try
        {
            _ = Engine.ReadI2pSeedHistory(state, new(Origin: "download", ExpectedRevision: page.Revision), false);
            throw new InvalidOperationException("A history revision from another filter was accepted.");
        }
        catch (I2pSeedHistoryChangedException) { }
        page.Items[0].Run.DhtRounds[0].Announcements[0] = new("changed", 0, false, false, "changed", TimeSpan.Zero, started);
        page.Items[0].Run.DhtRounds[0] = new("changed");
        var exact = Engine.FindI2pSeedReceipt(state, runId.ToUpperInvariant());
        if (exact.Run.DhtRounds is not [{ Code: "confirmed" }] ||
            Engine.FindI2pSeedReceipt(state, "previous-download-fixture").Run.RunId is not null ||
            Engine.FindI2pSeedReceipt(state, evictedId) is not { TaskId: "evicted-fixture", Local: false })
            throw new InvalidOperationException("Both exact and legacy I2P run identifiers must resolve.");
        exact.Run.DhtRounds[0] = new("changed");
        if (state.I2pSeedHistory[0].Run.DhtRounds[0] is not { Code: "confirmed", Announcements: [{ Outcome: "confirmed" }] })
            throw new InvalidOperationException("Returned I2P receipts must not alter persisted evidence.");
    }

    internal const string LocalFixtureFile = "i2p-seed-local-fixture.bin";

    internal static async Task RunLocal(string directory)
    {
        CheckHistory();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var data = SeedData();
        var (raw, info, _, _) = Metadata(data);
        var seed = new Torrent.SeedSource(raw);
        string path = Path.Combine(directory, LocalFixtureFile);
        await File.WriteAllBytesAsync(path, data, deadline.Token);

        I2pSeedLocalVerification? receipt = null;
        await seed.VerifyI2pSeedFiles(path, deadline.Token, proof => receipt = proof);
        if (receipt is not { Outcome: "verified", Files: 1, TotalPieces: 3, CheckedPieces: 3 } ||
            receipt.CheckedPieceBytes != data.LongLength || receipt.FinishedAt < receipt.StartedAt ||
            receipt.InfoHash != Convert.ToHexString(SHA256.HashData(info)) ||
            receipt.MetainfoSha256 != Convert.ToHexString(SHA256.HashData(raw)))
            throw new InvalidOperationException("The receipt must identify the metainfo and all verified bytes.");

        var timestamp = File.GetLastWriteTimeUtc(path);
        data[32768] ^= 1;
        await File.WriteAllBytesAsync(path, data, deadline.Token);
        File.SetLastWriteTimeUtc(path, timestamp);
        receipt = null;
        try
        {
            await seed.VerifyI2pSeedFiles(path, deadline.Token, proof => receipt = proof);
            throw new InvalidOperationException("The modified second I2P piece was accepted.");
        }
        catch (IOException) when (receipt is
            { Outcome: "failed", CheckedPieces: 1, CheckedPieceBytes: 32768, TotalPieces: 3 }) { }

        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        receipt = null;
        try
        {
            await seed.VerifyI2pSeedFiles(path, cancelled.Token, proof => receipt = proof);
            throw new InvalidOperationException("A cancelled verification completed.");
        }
        catch (OperationCanceledException) when (receipt is
            { Outcome: "cancelled", CheckedPieces: 0, CheckedPieceBytes: 0, TotalPieces: 3 }) { }
        Console.WriteLine("I2P local verification and receipt history passed without starting a SAM session.");
    }

    private static byte[] SeedData() =>
        Enumerable.Range(0, 5 * 16384 - 153).Select(index => (byte)(index % 251)).ToArray();

    private static (byte[] Raw, byte[] Info, byte[] Root, byte[] Proofs) Metadata(byte[] data)
    {
        var leaves = Enumerable.Range(0, 8).Select(index => index * 16384 < data.Length
            ? SHA256.HashData(data.AsSpan(index * 16384, Math.Min(16384, data.Length - index * 16384))) : new byte[32]).ToArray();
        var pieces = Enumerable.Range(0, 4).Select(index => Hash(leaves[2 * index], leaves[2 * index + 1])).ToArray();
        byte[] right = Hash(pieces[2], pieces[3]);
        byte[] root = Hash(Hash(pieces[0], pieces[1]), right);
        byte[] proofs = [.. leaves[0], .. leaves[1], .. pieces[1], .. right];
        byte[] info = [.. "d9:file treed8:seed.bind0:d6:lengthi"u8, .. Encoding.ASCII.GetBytes(data.Length.ToString()),
            .. "e11:pieces root32:"u8, .. root, .. "eee12:meta versioni2e4:name8:seed.bin12:piece lengthi32768ee"u8];
        const string tracker = "http://tracker.example.i2p/announce";
        byte[] raw = [.. Encoding.ASCII.GetBytes($"d8:announce{tracker.Length}:{tracker}4:info"), .. info,
            .. "12:piece layersd32:"u8, .. root, .. "96:"u8, .. pieces[0], .. pieces[1], .. pieces[2], .. "ee"u8];
        return (raw, info, root, proofs);

        static byte[] Hash(byte[] left, byte[] right) => SHA256.HashData(left.Concat(right).ToArray());
    }
}
