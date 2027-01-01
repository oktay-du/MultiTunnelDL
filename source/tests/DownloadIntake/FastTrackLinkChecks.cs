using MultiTunnelDL.Core;

internal static class FastTrackLinkChecks
{
    internal static void Run()
    {
        const string hash = "00112233445566778899aabbccddeeff00112233";
        string base64 = Convert.ToBase64String(Convert.FromHexString(hash));
        string sig = $"sig2dat:///|File:Archiv mit Leerzeichen.zip|Length:2147483649Bytes,2097153KB|UUHash:={base64}|";
        var expected = new FastTrackLinkPreview("sig2dat", "Archiv mit Leerzeichen.zip", 2147483649L, "uuhash", hash);
        if (FastTrackLink.Preview(sig) != expected || Engine.ParseIntakeText(sig).Single().Value != sig)
            throw new Exception("The Sig2Dat preview or clipboard parser lost the legacy metadata.");

        string unpadded = $"sig2dat://|File:Archiv%20mit%20Leerzeichen.zip|Length:2147483649Bytes|UUHash:{base64[..^1]}";
        if (FastTrackLink.Preview(unpadded) != expected)
            throw new Exception("Older Sig2Dat hash wrapping was rejected.");
        CheckExport(sig + $"File:Zweite Probe.bin|Length:1 Bytes|UUHash:={base64}|", 2);
        CheckExport($"<a HREF=\"{sig.Replace("Archiv mit Leerzeichen.zip", "A &amp; B's Probe.zip")}\">Probe</a>", 1, "A & B's Probe.zip");
        CheckExport($"[URL={sig}]Probe[/URL]", 1);
        CheckExport($"File: Probe.bin\r\nLength: 1 Bytes, 0KB\r\nUUHash: ={base64}\r\n", 1, "Probe.bin");

        string magnet = $"magnet:?xt=urn%3Akzhash%3A{hash}&dn=Archiv+%2B+Daten.zip&xl=0&xs=https%3A%2F%2Fexample.invalid%2F";
        if (!FastTrackLink.IsPreviewLink(magnet) || FastTrackLink.Preview(magnet) !=
            new FastTrackLinkPreview("magnet", "Archiv + Daten.zip", 0, "kzhash", hash))
            throw new Exception("FastTrack magnet query fields were decoded incorrectly.");
        string multiNetwork = magnet + $"&xt=urn:btih:{hash}";
        if (FastTrackLink.IsPreviewLink(multiNetwork) || Engine.ParseIntakeText(multiNetwork, supportedOnly: true).Length != 1 ||
            Engine.ParseIntakeText(magnet, supportedOnly: true).Length != 1)
            throw new Exception("A hybrid magnet changed routing or a FastTrack magnet did not reach the links collector.");
        var known = FastTrackSource.Parse(sig);
        if (known.Size != 2147483649L || known.Peers.Length != 0 || known.Key != FastTrackSource.Parse(known.Link).Key ||
            FastTrackLink.Preview(sig).DownloadLink != known.Link)
            throw new Exception("Sig2Dat did not become a portable FastTrack lookup with the original identity.");
        string extendedHash = hash + "00112233445566778899aabbccddeeff";
        if (FastTrackLink.Preview($"magnet:?xt=urn:kzhash:{extendedHash}").HashHex != extendedHash)
            throw new Exception("A documented extended FastTrack identifier was truncated.");

        Reject(sig.Replace("Bytes,", "Bytesx,", StringComparison.Ordinal));
        Reject(sig.Replace("|File:", "|File:Other.zip|File:", StringComparison.Ordinal));
        Reject(magnet.Replace("Archiv+%2B+Daten.zip", "..%2fDaten.zip", StringComparison.Ordinal));
        Reject(magnet + "&xl=1");
        Reject("magnet:?xt=urn:btih:" + hash);

        var ranges = LegacyIpFilter.Preview("example.p2p", """
            # Example
            192.000.002.001 - 192.000.002.255 , 100 , Example, range
            Provider: Reference:198.51.100.0-198.51.100.255
            203.0.113.9 - 203.0.113.9
            203.0.113.10, 203.0.113.12, 200, Share
            203.0.113.9 - 203.0.113.8
            192.0.2.1 - 192.0.2.9, 256, Invalid
            example.invalid - 192.0.2.9
            """, CancellationToken.None);
        if (ranges.RangeCount != 4 || ranges.IssueCount != 3 ||
            ranges.Ranges[0] != new LegacyIpRange(2, "ipfilter.dat", "192.0.2.1", "192.0.2.255", 100, "Example, range") ||
            ranges.Ranges[1] != new LegacyIpRange(3, "peerguardian", "198.51.100.0", "198.51.100.255", null, "Provider: Reference") ||
            ranges.Ranges[3] != new LegacyIpRange(5, "ipfilter.dat", "203.0.113.10", "203.0.113.12", 200, "Share"))
            throw new Exception("The legacy IP list preview altered range order, level or label.");
    }

    private static void Reject(string input)
    {
        try { _ = FastTrackLink.Preview(input); }
        catch (FormatException) { return; }
        throw new Exception("Invalid FastTrack metadata was accepted.");
    }

    private static void CheckExport(string text, int count, string? name = null)
    {
        var preview = FastTrackLink.PreviewExport(text);
        if (preview.Entries.Length != count || preview.Issues.Length != 0 ||
            name is not null && preview.Entries[0].FileName != name)
            throw new Exception("A K-Sig export was not decoded as expected.");
    }
}
