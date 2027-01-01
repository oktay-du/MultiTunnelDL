using MultiTunnelDL.Core;

internal static class Ed2kFileChecks
{
    internal static async Task Run(string directory)
    {
        Check(Convert.ToHexStringLower(Digest([])) == "31d6cfe0d16ae931b73c59d7e0c089c0", "Empty MD4 vector");
        Check(Convert.ToHexStringLower(Digest("abc"u8)) == "a448017aaf21d8525fc10ae87aa6729d", "MD4 vector abc");
        Check(Convert.ToHexStringLower(Digest("ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789"u8)) ==
            "043f8582f241db351ce627e153e7f0e4", "MD4 padding across two blocks");
        var incremental = new Md4();
        var streamBytes = Enumerable.Range(0, 250).Select(value => (byte)value).ToArray();
        foreach (var value in streamBytes) incremental.Append([value]);
        Check(incremental.Finish().SequenceEqual(Digest(streamBytes)), "Incremental MD4");

        var path = Path.Combine(directory, "Prüfung #1.bin");
        await File.WriteAllBytesAsync(path, "abc"u8.ToArray());
        var first = await Ed2kFile.Read(path, null, default);
        var parsed = Ed2kFile.Parse(first.Link);
        Check(parsed == new Ed2kFileLink("Prüfung #1.bin", 3, "a448017aaf21d8525fc10ae87aa6729d"), "Canonical escaped link");
        Check((await Ed2kFile.Read(path, first.Link, default)).Matches == true, "Local file verification");
        Check((await Ed2kFile.Read(path, first.Link.Replace("|3|", "|4|"), default)).Matches == false, "Size mismatch");
        Reject(() => Ed2kFile.Parse(first.Link.Replace("Pr%C3%BCfung%20%231.bin", "%2e%2e%2fescape")));
        Reject(() => Ed2kFile.Parse("ed2k://|server|host|4661|/"));

        byte[] block = new byte[Ed2kFile.PartSize];
        new Random(9).NextBytes(block);
        await File.WriteAllBytesAsync(path, block);
        var exact = await Ed2kFile.Read(path, null, default);
        var one = Digest(block);
        Check(exact.AlternateDigest == Convert.ToHexStringLower(one) &&
            exact.Digest == Convert.ToHexStringLower(Digest([.. one, .. Digest([])])), "Exact part-size variants");
        Check((await Ed2kFile.Read(path, exact.Link.Replace(exact.Digest, exact.AlternateDigest!), default)).Matches == true,
            "Legacy link at exact part boundary");
        await using (var file = new FileStream(path, FileMode.Append))
            await file.WriteAsync(new byte[] { 7 });
        var spanning = await Ed2kFile.Read(path, null, default);
        Check(spanning.Digest == Convert.ToHexStringLower(Digest([.. one, .. Digest([7])])) &&
            spanning.AlternateDigest is null, "Multiblock eD2k aggregation");

        var state = Storage.Read();
        state.Jobs.Add(new("ed2k-fixture", "https://example.invalid/fixture.bin", "example.invalid") { Status = "Finished", File = path });
        Storage.Save(state);
        await using var engine = new Engine(false, allowLocalTestProxy: false, offlineFixture: true);
        engine.SetTaskChecksum("ed2k-fixture", spanning.Link);
        Check((await engine.CheckTaskChecksum("ed2k-fixture", default)) is { Algorithm: "ED2K", Matches: true },
            "A full eD2k link can verify an existing task");
        engine.SetTaskChecksum("ed2k-fixture", spanning.Link.Replace($"|{spanning.Size}|", $"|{spanning.Size + 1}|"));
        Check((await engine.CheckTaskChecksum("ed2k-fixture", default)).Matches == false,
            "A task preserves the length from the comparison link");
        engine.SetTaskChecksum("ed2k-fixture", spanning.Digest);
        Check((await engine.CheckTaskChecksum("ed2k-fixture", default)).Algorithm == "MD5",
            "A bare 32-digit checksum still means MD5");
        Console.WriteLine("Offline eD2k file links and hashes verified, including both exact-boundary variants.");
    }

    private static byte[] Digest(ReadOnlySpan<byte> bytes)
    {
        var hash = new Md4();
        hash.Append(bytes);
        return hash.Finish();
    }

    private static void Check(bool condition, string name)
    {
        if (!condition) throw new InvalidOperationException(name);
    }

    private static void Reject(Action action)
    {
        try { action(); }
        catch (FormatException) { return; }
        throw new InvalidOperationException("Expected an invalid eD2k link to be rejected.");
    }
}
