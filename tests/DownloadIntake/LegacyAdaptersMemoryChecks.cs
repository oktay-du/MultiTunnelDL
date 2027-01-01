using MultiTunnelDL.Core;

internal static class LegacyAdaptersMemoryChecks
{
    internal static Task Run(string folder, string suite) => NzbLoopbackOfflineChecks.WithEmptyStorage(folder, async directory =>
    {
        var files = suite switch
        {
            "gnutella" => new[] { ".dna-gnutella-offline.part", ".dna-gnutella-restart-fixture.part", ".dna-thex-resume.part" },
            "winmx" => new[] { "fixture.wsx", "saved-wpn-fixture.wsx", "wpn-reviewed.bin", "wpn-copy.bin", "wpn-rejected.bin",
                "wpn-interrupted.bin", "wpn-resumed.bin" },
            "ares" => new[] { ".dna-ares-fixture.part", ".dna-ares-interrupted.part", ".dna-ares-retry.part", ".dna-ares-corrupt.part",
                ".dna-ares-parallel.part" },
            "fasttrack" => new[] { "kaaza-fasttrack-proof.dat", "ksig-fasttrack-proof.txt", "fasttrack-range.part" },
            "overlay" => [I2pSeedFixtureChecks.LocalFixtureFile],
            _ => throw new FormatException("Unknown legacy memory test.")
        };
        if (files.Any(file => Path.Exists(Path.Combine(directory, file))))
            throw new IOException("The legacy fixture needs free output filenames.");
        try
        {
            switch (suite)
            {
                case "gnutella":
                    await GnutellaOfflineChecks.Run(directory);
                    await MojitoOfflineChecks.Run();
                    break;
                case "winmx":
                    await using (var engine = new Engine(false, allowLocalTestProxy: false, offlineFixture: true))
                        await WinMxWsxChecks.Run(engine, directory);
                    await WinMxWpnChecks.Run(directory);
                    break;
                case "ares":
                    AresLinkChecks.Run();
                    await AresNativeChecks.Run(directory);
                    break;
                case "fasttrack":
                    FastTrackLinkChecks.Run();
                    await FastTrackDatChecks.Run(directory);
                    await FastTrackWireChecks.Run(directory);
                    break;
                case "overlay":
                    LegacyOverlayChecks.Run();
                    await LegacyOverlayChecks.AzureusExchange();
                    await LegacyOverlayChecks.BiglyBtChatExchange();
                    await CheckSamReply();
                    await I2pSamOfflineChecks.Run();
                    await I2pSamDatagramOfflineChecks.Run();
                    await I2pSeedFixtureChecks.RunLocal(directory);
                    await I2pSeedFixtureChecks.RunSimulatedPeers(directory);
                    await BiglyBtProfileChecks.RunFromExistingFolder(directory);
                    await BiglyBtProfileChecks.ReadActiveProfileFromMemory(directory);
                    break;
            }
            Console.WriteLine($"In-memory legacy adapter checks passed for {suite}.");
        }
        finally
        {
            foreach (string file in files) File.Delete(Path.Combine(directory, file));
        }
    });

    private static async Task CheckSamReply()
    {
        byte[] binary = [0, 255, 16];
        using var input = new MemoryStream([.. "PING fixture\r\nSTREAM STATUS RESULT=OK\r\n"u8, .. binary]);
        using var output = new MemoryStream();
        using var stream = new FeatureBatchChecks.DuplexFixture(input, output);
        string reply = await I2pSamSession.ReadReply(stream, default);
        byte[] remaining = new byte[binary.Length];
        await stream.ReadExactlyAsync(remaining);
        if (I2pSamSession.Field(reply, "RESULT") != "OK" || !remaining.AsSpan().SequenceEqual(binary) ||
            !output.ToArray().AsSpan().SequenceEqual("PONG fixture\n"u8))
            throw new InvalidOperationException("SAM must answer PING without consuming binary payload after the status line.");

        foreach (string malformed in new[]
        {
            "STREAM STATUS RESULT=OK RESULT=I2P_ERROR",
            "HELLO REPLY VERSION=3.2 MESSAGE=\"unterminated",
            "SESSION STATUS MESSAGE=\"quoted RESULT=OK\" RESULT=NOVERSION RESULT=OK"
        })
        {
            var field = malformed.StartsWith("HELLO", StringComparison.Ordinal) ? "VERSION" : "RESULT";
            if (I2pSamSession.Field(malformed, field) is not null)
                throw new InvalidOperationException("SAM must reject duplicate status fields and malformed trailing fields.");
        }
        Console.WriteLine("SAM answered a control ping, preserved binary payload and rejected contradictory reply fields.");
    }
}
