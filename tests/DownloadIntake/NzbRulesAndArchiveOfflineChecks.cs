using System.IO.Compression;
using MultiTunnelDL.Core;

internal static partial class UsenetPar2Checks
{
    internal static Task CheckRulesAndArchivesOffline(string folder) =>
        NzbLoopbackOfflineChecks.WithEmptyStorage(folder, async directory =>
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(25));
            await CheckNewsLimits(timeout.Token);
            await CheckCategoryArchiveRules(directory, timeout.Token);
            await CheckReviewedArchiveRetry(directory, timeout.Token);
        });

    private static async Task CheckReviewedArchiveRetry(string directory, CancellationToken token)
    {
        const string id = "offline-nzb-archive-retry";
        string stem = $"mtdl-archive-{Guid.NewGuid():N}";
        string first = Path.Combine(directory, stem + "-a.zip");
        string second = Path.Combine(directory, stem + "-b.zip");
        string outputA = Path.Combine(directory, stem + "-a.bin");
        string outputB = Path.Combine(directory, stem + "-b.bin");
        const string earlier = "first extracted file";
        const string intended = "second file";
        const string other = "other bytes";
        try
        {
            await WriteZip(first, outputA, earlier, token);
            await WriteZip(second, outputB, intended, token);
            var secondBytes = await File.ReadAllBytesAsync(second, token);
            var secondTime = File.GetLastWriteTimeUtc(second);
            await File.WriteAllTextAsync(outputA, earlier, token);
            await File.WriteAllTextAsync(outputB, other, token);

            var testState = new State
            {
                ArchiveOptions = new(Path.GetDirectoryName(directory)!, Subfolder: true),
                Jobs = [new(id, "offline.nzb", "usenet")
                {
                    Kind = "usenet", Status = "Finished", File = directory,
                    ArchiveInputNames = [Path.GetFileName(first), Path.GetFileName(second)],
                    ArchiveRunOptions = new(directory, Subfolder: false),
                    Archive = new("cancelled") { AttemptId = "prior-fixture-run" }
                }]
            };
            Storage.Save(testState);
            string? failedAttempt;
            await using (var engine = new Engine(false, allowLocalTestProxy: false, offlineFixture: true))
            {
                var preview = engine.PreviewArchiveWork(id);
                Check(preview is { CanRetry: true, VerifyExistingFiles: true, Groups.Length: 2, Revision.Length: 64 } &&
                    preview.OutputRoot == directory && preview.Groups.Select(group => group.Input).SequenceEqual([first, second]),
                    "Retry must use the saved directory and the actual reviewed archives.");
                engine.RetryArchiveTask(id, expectedRevision: preview.Revision);
                await engine.RunUntilIdle(token);
                var failed = engine.TaskDetails(id).Archive;
                Check(failed is { Status: "failed", CheckpointedAt: not null, PreviousAttemptId: "prior-fixture-run", InputReceipts:
                    [{ GroupNumber: 1, Outcome: "finished", VerifiedExistingFiles: 1, WrittenFiles: 0, ReviewedVolumes: 1 },
                     { GroupNumber: 2, Outcome: "failed", WrittenFiles: 0, ReviewedVolumes: 1 }] } &&
                    await File.ReadAllTextAsync(outputB, token) == other, "A conflict in archive two must preserve existing data and the first group's receipt.");
                failedAttempt = failed!.AttemptId;
            }

            await using var reopened = new Engine(false, allowLocalTestProxy: false, offlineFixture: true);
            var stale = reopened.PreviewArchiveWork(id);
            Check(reopened.TaskDetails(id).Archive?.AttemptId == failedAttempt && stale.Revision is { Length: 64 },
                "The failed attempt and its review must still be available after reopening.");
            await WriteZip(second, outputB, other, token, overwrite: true);
            File.SetLastWriteTimeUtc(second, secondTime);
            Check(new FileInfo(second).Length == secondBytes.Length && File.GetLastWriteTimeUtc(second) == secondTime,
                "The fixture must change content while keeping length and modification time.");
            try
            {
                reopened.RetryArchiveTask(id, expectedRevision: stale.Revision);
                throw new InvalidOperationException("A stale review accepted different archive bytes.");
            }
            catch (ArchiveRetryRevisionException error) when (error.CurrentRevision is { Length: 64 }) { }
            Check(reopened.TaskDetails(id).Archive?.AttemptId == failedAttempt &&
                await File.ReadAllTextAsync(outputB, token) == other, "A stale review must leave the previous attempt and output alone.");

            await File.WriteAllBytesAsync(second, secondBytes, token);
            File.SetLastWriteTimeUtc(second, secondTime);
            File.Delete(outputB);
            var ready = reopened.PreviewArchiveWork(id);
            reopened.RetryArchiveTask(id, expectedRevision: ready.Revision);
            await reopened.RunUntilIdle(token);
            var finished = Engine.SavedTaskDetails(id);
            Check(finished.Archive is { Status: "finished", InputReceipts:
                [{ GroupNumber: 1, VerifiedExistingFiles: 1, WrittenFiles: 0 },
                 { GroupNumber: 2, VerifiedExistingFiles: 0, WrittenFiles: 1 }] } &&
                finished.Archive.PreviousAttemptId == failedAttempt && finished.Archive.ReviewedRevision == ready.Revision &&
                finished.PreviousArchiveAttempts.Any(attempt => attempt.AttemptId == failedAttempt && attempt.Status == "failed") &&
                await File.ReadAllTextAsync(outputA, token) == earlier && await File.ReadAllTextAsync(outputB, token) == intended,
                "Retry must verify the prior output, restore the missing file and retain both archive attempts.");
            Console.WriteLine("Reviewed NZB archive retry preserved its destination and receipts, rejected changed bytes with identical metadata and completed after restart.");
        }
        finally
        {
            foreach (var file in new[] { first, second, outputA, outputB }) File.Delete(file);
        }

        static async Task WriteZip(string path, string memberPath, string content, CancellationToken token, bool overwrite = false)
        {
            await using var stream = new FileStream(path, overwrite ? FileMode.Truncate : FileMode.CreateNew, FileAccess.Write);
            using var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true);
            var entry = archive.CreateEntry(Path.GetFileName(memberPath), CompressionLevel.NoCompression);
            entry.LastWriteTime = new DateTimeOffset(2024, 1, 1, 0, 0, 0, TimeSpan.Zero);
            await using var entryStream = entry.Open();
            await entryStream.WriteAsync(System.Text.Encoding.UTF8.GetBytes(content), token);
        }
    }
}
