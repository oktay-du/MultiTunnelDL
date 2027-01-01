using System.Security.Cryptography;
using System.Text.Json;
using MultiTunnelDL.Core;

internal static class InstalledBiglyBtProfileChecks
{
    internal static Task Run(string dataFolder, string profilePath) =>
        NzbLoopbackOfflineChecks.WithEmptyStorage(dataFolder, _ => Check(profilePath));

    private static async Task Check(string path)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var token = deadline.Token;
        path = Path.GetFullPath(path);
        var active = Path.Combine(Path.GetDirectoryName(path)!, "active");
        var before = await Digest(path, token);
        var preview = await Engine.PreviewBiglyBtProfile(path, 0, Engine.BiglyBtProfileImportLimit, token);
        if (preview.ProfileRevision != before)
            throw new IOException("The on-disk BiglyBT profile changed during preview.");
        var candidates = preview.Entries.Where(entry => entry is { MetadataSource: "profile-state", Revision.Length: 64 } &&
            string.Equals(Path.GetDirectoryName(entry.MetadataPath), active, StringComparison.OrdinalIgnoreCase)).ToArray();
        if (candidates.Length == 0)
            throw new IOException("The BiglyBT profile contains no usable entries with local active metadata.");

        var entries = candidates.DistinctBy(entry => (entry.InfoHash, entry.ImportNetwork)).ToArray();
        var sources = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in entries)
            sources[entry.MetadataPath!] = await Digest(entry.MetadataPath!, token);
        foreach (var entry in entries)
        {
            var files = await Engine.PreviewBiglyBtProfileFiles(new(path, entry.Index, preview.ProfileRevision, entry.Revision), token);
            if (files.Total != entry.TotalFiles || files.Selected != entry.SelectedFiles || files.EntryRevision != entry.Revision ||
                files.Files.Any(file => file.Selected != file.SavedSelected))
                throw new InvalidOperationException("The real profile's file preview lost its saved selection.");
        }

        BiglyBtProfileSelection[] selections = entries.Select(entry => new BiglyBtProfileSelection(entry.Index, entry.Revision!, entry.ImportNetwork)).ToArray();
        var input = new BiglyBtProfileQueueInput(path, selections, UseSavedDestinations: true, ExpectedProfileRevision: preview.ProfileRevision);
        var review = await Engine.ReviewBiglyBtProfileSelection(input, token);
        if (review.Entries.Length != entries.Length || review.Issues.Length != 0 || review.Revision.Length != 64)
            throw new InvalidOperationException("The on-disk profile selection could not be reviewed.");
        var approved = input with { ExpectedSelectionRevision = review.Revision };

        await using (var engine = new Engine(false, allowLocalTestProxy: false, offlineFixture: true))
        {
            try
            {
                await engine.QueueBiglyBtProfile(approved with { UseSavedDestinations = false }, token);
                throw new InvalidOperationException("Changing the destination policy reused a previous selection confirmation.");
            }
            catch (BiglyBtProfileSelectionChangedException) { }
            if (Storage.Read().Jobs.Count != 0) throw new IOException("A stale confirmation added a download.");

            var first = JsonSerializer.SerializeToElement(await engine.QueueBiglyBtProfile(approved, token), Storage.Json);
            if (first.GetProperty("queue").GetProperty("added").GetArrayLength() != entries.Length)
                throw new IOException("The reviewed entries did not enter the isolated download queue.");
            var replay = JsonSerializer.SerializeToElement(await engine.QueueBiglyBtProfile(approved, token), Storage.Json);
            var repeated = replay.GetProperty("queue");
            if (repeated.GetProperty("added").GetArrayLength() != 0 || repeated.GetProperty("duplicates").GetInt32() != entries.Length)
                throw new IOException("Replaying a confirmed profile import created duplicates.");
        }

        var jobs = Storage.Read().Jobs;
        if (jobs.Count != entries.Length)
            throw new IOException("The saved queue did not reopen with the expected number of profile jobs.");
        foreach (var entry in entries)
        {
            var approvedRow = review.Entries.Single(row => row.Index == entry.Index);
            var job = jobs.Single(job => job.BiglyBtProfile?.EntryIndex == entry.Index);
            var origin = job.BiglyBtProfile!;
            if (job is not { Status: "Paused", File.Length: 0, Bytes: 0, TorrentData: { } encoded } ||
                origin.ProfileRevision != preview.ProfileRevision || origin.EntryRevision != entry.Revision ||
                origin.MetadataSource != "profile-state" || origin.Network != approvedRow.Network ||
                job.OutputFolder != approvedRow.Folder || job.OutputNamePattern != approvedRow.NamePattern ||
                job.TorrentPeerSources != entry.PeerSources ||
                (entry.Category is not null && job.ContentCategory != entry.Category))
                throw new IOException("A saved BiglyBT job lost its pause, source, destination or peer-source policy.");
            var metadata = Torrent.InspectProfileMetainfo(Convert.FromBase64String(encoded), job.TorrentPreferV2);
            if (!string.Equals(metadata.Files.InfoHash, approvedRow.InfoHash, StringComparison.OrdinalIgnoreCase) ||
                (job.TorrentSelection?.Indices.Length ?? metadata.Files.Files.Length) != approvedRow.FileCount)
                throw new IOException("Imported metainfo does not preserve the reviewed hash and file selection.");
        }

        if (await Digest(path, token) != before)
            throw new IOException("The input profile changed during the check.");
        foreach (var (file, digest) in sources)
            if (await Digest(file, token) != digest) throw new IOException("An active input file changed during the check.");
        Console.WriteLine($"BiglyBT on-disk profile: {preview.Total} entries, {candidates.Length} verified via active, {jobs.Count} paused imports reopened.");
        Console.WriteLine($"Network policy: {entries.Count(entry => entry.ImportNetwork == "public")} public, {entries.Count(entry => entry.ImportNetwork == "i2p")} I2P. Source hashes unchanged.");
    }

    private static async Task<string> Digest(string path, CancellationToken token)
    {
        await using var input = File.OpenRead(path);
        return Convert.ToHexStringLower(await SHA256.HashDataAsync(input, token));
    }
}
