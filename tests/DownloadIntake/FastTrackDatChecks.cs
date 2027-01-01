using MultiTunnelDL.Core;

internal static class FastTrackDatChecks
{
    // Synthetic source, tag and range following the K-Dat 1.2.5 structure.
    private const string FooterHex =
        "00000000010000005465696c2e62696e00687474703a2f2f6578616d706c652e696e76616c69642f007b0000000011" +
        "2233445566778899aabbccddeeff001122330c54abf600000000000000000000000000000000000000000000000000" +
        "0000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000" +
        "0000000000000000000000000000000000000000000000000000000000000000000000000000000100000003000000" +
        "1400000000112233445566778899aabbccddeeff00112233000000000000000000000000433a5c507269766174655c" +
        "466978747572652e62696e00000000000100000001000000000000000a000000ffffffff0c54abf600000000004b41" +
        "5a41180109b41c74";

    internal static async Task Run(string directory)
    {
        byte[] footer = Convert.FromHexString(FooterHex);
        byte[] bytes = [1, 2, 3, .. footer];
        using var input = new MemoryStream(bytes);
        var preview = await FastTrackDat.Preview(input, "example.dat", CancellationToken.None);
        if (preview.SourceFile != "example.dat" || preview.FileName != "Fixture.bin" || preview.Size != 4138423308L ||
            preview.SourceCount != 1 || preview.ChunkCount != 1 || preview.MetadataBytes != 280 ||
            !preview.Hashes.SequenceEqual(["00112233445566778899aabbccddeeff00112233"]))
            throw new Exception("The FastTrack DAT reader lost bounded footer metadata or returned another path.");

        string dat = Path.Combine(directory, "kaaza-fasttrack-proof.dat");
        await File.WriteAllBytesAsync(dat, bytes);
        var reviewedDat = await Engine.PreviewFastTrackImport(dat, default);
        bytes[0] ^= 1;
        await File.WriteAllBytesAsync(dat, bytes);
        var datInputs = await Engine.PrepareFastTrackImport(new(dat, reviewedDat.Sha256, [0]), default);
        if (reviewedDat.DigestScope != "dat-metadata-and-footer" || reviewedDat.ReviewedBytes != footer.Length ||
            datInputs is not [{ Kind: "fasttrack", FastTrackImport.DigestScope: "dat-metadata-and-footer" }])
            throw new InvalidOperationException("DAT approval must cover the bounded metadata independently of partial file data.");

        string export = Path.Combine(directory, "ksig-fasttrack-proof.txt");
        string first = Engine.FastTrackDownloadLink("00112233445566778899aabbccddeeff00112233", 42, "One");
        string magnet = "magnet:?xt=urn:kzhash:00112233445566778899aabbccddeeff00112233&dn=One&xl=42";
        await File.WriteAllTextAsync(export, magnet);
        var reviewedExport = await Engine.PreviewFastTrackImport(export, default);
        var imported = await Engine.PrepareFastTrackImport(new(export, reviewedExport.Sha256, [0]), default);
        if (reviewedExport.DigestScope != "whole-file" || imported.Single().Value != first ||
            imported[0].FastTrackImport?.Sha256 != reviewedExport.Sha256)
            throw new InvalidOperationException("A reviewed K-Sig entry preserves its identity and provenance.");
        await File.AppendAllTextAsync(export, "\n");
        try
        {
            _ = await Engine.PrepareFastTrackImport(new(export, reviewedExport.Sha256, [0]), default);
            throw new InvalidOperationException("A changed export reused the prior import approval.");
        }
        catch (FastTrackImportChangedException error) when (error.CurrentSha256 != reviewedExport.Sha256) { }

        bytes[3] ^= 1;
        await Reject(bytes);
        await Reject(footer[1..]);

        // Published Sig2Dat sample vectors, spanning the first middle block boundary.
        await CheckIdentity(1, "93b885adfe0da089cdf634904fd59f71feffffff", 1);
        await CheckIdentity(17_391_616, "90aeded9922cf8946ea7858635493724dfbbfba8", 6 * 307200);
        await CheckIdentity(17_391_617, "90aeded9922cf8946ea7858635493724dcd532ac", 7 * 307200);
    }

    private static async Task Reject(byte[] contents)
    {
        using var input = new MemoryStream(contents);
        try { _ = await FastTrackDat.Preview(input, "bad.dat", CancellationToken.None); }
        catch (FormatException) { return; }
        throw new Exception("An invalid FastTrack DAT footer was accepted.");
    }

    private static async Task CheckIdentity(int size, string expected, long bytesRead)
    {
        using var input = new MemoryStream(new byte[size]);
        var identity = await FastTrackIdentity.Read(input, "sample.bin", CancellationToken.None);
        if (identity.HashHex != expected || identity.SampledBytes != bytesRead)
            throw new Exception("The FastTrack identifier disagreed with a Sig2Dat sample vector.");
    }
}
