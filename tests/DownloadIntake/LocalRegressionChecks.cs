internal static class LocalRegressionChecks
{
    internal static Task Run(string existingFolder, string name) => name switch
    {
        "tunnel-start" => RunInFolder(existingFolder, _ => TunnelStartPolicyChecks.Run()),
        "utp" => UtpOfflineChecks.Run(),
        "gopeed-redirects" => GopeedFetchChecks.Run(),
        "domain-filters" => RunInFolder(existingFolder, DomainFilterChecks.Run,
            "dns-filters-fixture.zip", "exported.txt", "github.txt"),
        "ed2k-file" => RunInFolder(existingFolder, Ed2kFileChecks.Run, "Prüfung #1.bin"),
        "ed2k-collections" => RunInFolder(existingFolder, NostalgiaChecks.Run,
            "example.emulecollection", "binary.emulecollection"),
        "shell-formats" => RunInFolder(existingFolder, ShellFormatChecks.Run,
            "sample.btsearch", "updated.btsearch", "sample.meta4", "sample.nzb.gz", "sample.dlc",
            "wireguard-with-comments.conf"),
        "npvs" => RunInFolder(existingFolder, NpvsChecks.Run, "passphrase.npvs"),
        "youtube-intake" => RunInFolder(existingFolder, YouTubeIntakeChecks.Run, "yt-dlp.exe"),
        _ => throw new ArgumentException("Unknown local regression case.", nameof(name))
    };

    private static Task RunInFolder(string existingFolder, Func<string, Task> run, params string[] filenames) =>
        NzbLoopbackOfflineChecks.WithEmptyStorage(existingFolder, async folder =>
        {
            string[] files = filenames.Select(name => Path.Combine(folder, name)).ToArray();
            if (files.Any(Path.Exists))
                throw new IOException("The local regression needs free fixture filenames.");

            try { await run(folder); }
            finally
            {
                foreach (string file in files) File.Delete(file);
            }
        });
}
