using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace MultiTunnelDL.Core;

public sealed record LimeWireSettings(string RouteId, string Key);
public sealed record LimeWireFile(string Id, string Name, string LocalPath, string? JobId,
    string? Link, DateTimeOffset? ExpiresAt, string? LinkCode = null, string? AccountStamp = null)
{
    public LimeWireRecoveryReceipt? Recovery { get; init; }
    public bool ReplayedReceipt { get; init; }
    public string? ContentSha256 { get; init; }
    public string? UploadRunId { get; init; }
}
public sealed record LimeWireUploadReviewInput(string? Path, string? JobId = null, string? ExpectedRevision = null);
public sealed record LimeWireUploadPreview(string FileName, long Bytes, DateTimeOffset ModifiedAt, string RouteId,
    string Sha256, string? JobId, string Revision);
public sealed class LimeWireUploadChangedException() : IOException(I18n.Diagnostic("The file or LimeWire access differs from the upload preview.", "7dafeb539e7a"));
public sealed record LimeWireRecoveryPreview(string FileName, string CloudFileId, string RouteId, long Size, string Sha256,
    DateTimeOffset CommitStartedAt, string Revision);
public sealed record LimeWireRecoveryReceipt(long Size, string Sha256, DateTimeOffset VerifiedAt, string RouteId)
{
    public string? Revision { get; init; }
}
public sealed class LimeWireRecoveryChangedException() : IOException(I18n.Diagnostic("The LimeWire interface or file selection has been changed since the preview.", "2e0010178a93"));
public sealed class LimeWireResumeChangedException() : IOException(I18n.Diagnostic("LimeWire interface, account, expiration time or file have changed.", "e678e1e4af93"));
public sealed record LimeWireView(string? RouteId, bool Configured, LimeWireFile[] Files);
internal sealed record LimeWirePendingUpload(string AccountStamp, string Path, LimeWireUploadCheckpoint Checkpoint, DateTimeOffset UpdatedAt,
    string? JobId = null);
public sealed record LimeWirePendingView(string FileName, string? JobId, string State, long TotalBytes, long ConfirmedBytes,
    int ConfirmedParts, DateTimeOffset UpdatedAt, DateTimeOffset? ExpiresAt, DateTimeOffset? RetryAt)
{
    public string Mode { get; init; } = "multipart";
    public int? TotalParts { get; init; }
    public string? ResumeRevision { get; init; }
}
public sealed record LimeWireUploadStatus(string State, string FileName, string? RouteId, string? JobId, long SentFileBytes,
    long? TotalBytes, string? ConfirmedFileId, DateTimeOffset StartedAt, DateTimeOffset? FinishedAt, int? ConfirmedParts = null, int? TotalParts = null, long ResumedBytes = 0, long ConfirmedBytes = 0,
    DateTimeOffset? RetryAt = null, string? ErrorCode = null)
{
    public string? RunId { get; init; }
}

public sealed partial class Engine
{
    private readonly SemaphoreSlim limeWireMutation = new(1);
    private LimeWireUploadStatus? limeWireUpload;
    private static string LimeWireJournal => Path.Combine(Storage.Root, "limewire-uploads.bin");

    public LimeWireView LimeWireStatus()
    {
        lock (gate) return DescribeLimeWire(state);
    }

    public LimeWireUploadStatus? LimeWireTransfer()
    {
        lock (gate) return limeWireUpload;
    }

    internal static LimeWireView SavedLimeWireStatus() => DescribeLimeWire(Storage.Read());

    private static LimeWireView DescribeLimeWire(State snapshot) => new(snapshot.LimeWire?.RouteId, snapshot.LimeWire is not null,
        snapshot.LimeWireFiles.Select(file => file with { AccountStamp = null }).ToArray());

    public LimeWireView ConfigureLimeWire(string route, string key)
    {
        lock (gate)
        {
            if (!state.Profiles.Any(profile => profile.Id == route && profile.Type != "tor"))
                throw new FormatException(I18n.Diagnostic("Select a saved VPN, proxy or NPVT profile for LimeWire.", "c4be7a9e3594"));
            key = key.Trim();
            if (key.Length == 0) key = state.LimeWire?.Key ?? "";
            if (key.Length is < 8 or > 4096 || key.Any(character => character is < '!' or > '~'))
                throw new FormatException(I18n.Diagnostic("A valid LimeWire agent key is required.", "57efcd10b855"));
            var previous = state.LimeWire;
            state.LimeWire = new(route, key);
            try { Storage.Save(state); }
            catch { state.LimeWire = previous; throw; }
            return LimeWireStatus();
        }
    }

    public Task<LimeWireFile[]> LimeWireCloud(CancellationToken token) => WithLimeWire(async (client, _, ct) =>
    {
        var files = new Dictionary<string, LimeWireFile>(StringComparer.Ordinal);
        var cursors = new HashSet<string>(StringComparer.Ordinal);
        string? cursor = null;
        for (var page = 0; page < 25; page++)
        {
            var list = await client.List(cursor, ct);
            var entries = list.ValueKind == JsonValueKind.Array ? list : LimeWireClient.Get(list, "files", "items", "entries");
            if (entries.ValueKind != JsonValueKind.Array) throw new IOException(I18n.Diagnostic("LimeWire reports an unknown format for the file list.", "9569bf8473a1"));
            foreach (var file in entries.EnumerateArray())
            {
                var id = LimeWireClient.Read(file, "file_id", "fileId", "id");
                if (id is null) continue;
                var name = LimeWireClient.Read(file, "name", "filename", "file_name", "fileName") ?? id;
                files.TryAdd(id, new(id, name, "", null, null, null));
            }
            cursor = LimeWireClient.Read(list, "next_cursor", "nextCursor", "next_page_token", "nextPageToken");
            if (string.IsNullOrWhiteSpace(cursor) || !cursors.Add(cursor)) break;
        }
        return files.Values.ToArray();
    }, token);

    private sealed record LimeWireReviewedSource(string Path, string? JobId, LimeWireSettings Settings, string RouteFingerprint);

    private static LimeWireReviewedSource LimeWireUploadSource(State source, LimeWireUploadReviewInput input)
    {
        if (string.IsNullOrWhiteSpace(input.Path) == string.IsNullOrWhiteSpace(input.JobId))
            throw new FormatException(I18n.Diagnostic("Select a single local file or a completed order for the upload.", "aad3d0ffc249"));
        string path = input.Path ?? "";
        if (!string.IsNullOrWhiteSpace(input.JobId) && input.JobId is { } id)
        {
            var job = source.Jobs.FirstOrDefault(item => item.Id == id && item.Status == "Finished");
            path = job?.File ?? throw new IOException(I18n.Diagnostic("Select a completed download.", "20f3360546fc"));
        }
        var config = source.LimeWire ?? throw new IOException(I18n.Diagnostic("Set up LimeWire with agent key and fixed connection.", "2045729e2ee5"));
        var route = source.Profiles.FirstOrDefault(item => item.Id == config.RouteId && item.Enabled && item.Type != "tor")
            ?? throw new IOException(I18n.Diagnostic("The profile saved for LimeWire is not active.", "067314623412"));
        var fingerprint = Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
        { route.Id, route.Type, route.Data, route.LocalProxyPassword, route.JuicityUnderlayOverride }, Storage.Json)));
        if (!Path.IsPathFullyQualified(path)) throw new FormatException("Specify a complete local file path for the upload.");
        return new(Path.GetFullPath(path), input.JobId, config, fingerprint);
    }

    public async Task<LimeWireUploadPreview> PreviewLimeWireUpload(LimeWireUploadReviewInput input, CancellationToken token)
    {
        LimeWireReviewedSource source;
        lock (gate) source = LimeWireUploadSource(state, input);
        await using var file = LocalShareFiles.Open(source.Path);
        return await DescribeLimeWireUpload(source, file, token);
    }

    internal static async Task<LimeWireUploadPreview> PreviewSavedLimeWireUpload(LimeWireUploadReviewInput input, CancellationToken token)
    {
        var source = LimeWireUploadSource(Storage.Read(), input);
        await using var file = LocalShareFiles.Open(source.Path);
        return await DescribeLimeWireUpload(source, file, token);
    }

    private static async Task<LimeWireUploadPreview> DescribeLimeWireUpload(LimeWireReviewedSource source, FileStream file, CancellationToken token)
    {
        if (file.Length == 0) throw new IOException(I18n.Diagnostic("Select a file with content.", "7a68b17de1ac"));
        var modified = File.GetLastWriteTimeUtc(source.Path);
        var digest = Convert.ToHexStringLower(await SHA256.HashDataAsync(file, token));
        file.Position = 0;
        var revision = Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
        { source.Path, source.JobId, file.Length, digest, modified, source.Settings.RouteId, source.RouteFingerprint, Account = LimeWireStamp(source.Settings) },
            Storage.Json)));
        return new(Path.GetFileName(source.Path), file.Length, modified, source.Settings.RouteId, digest, source.JobId, revision);
    }

    public Task<LimeWireFile> UploadReviewedLimeWire(LimeWireUploadReviewInput input, CancellationToken token)
    {
        if (input.ExpectedRevision is not { Length: 64 } revision || !revision.All(Uri.IsHexDigit))
            throw new FormatException(I18n.Diagnostic("Provide the SHA-256 version of the LimeWire upload preview.", "b6df6b3fab3b"));
        if (string.IsNullOrWhiteSpace(input.Path) == string.IsNullOrWhiteSpace(input.JobId))
            throw new FormatException(I18n.Diagnostic("Select a single local file or a completed order for the upload.", "aad3d0ffc249"));
        return UploadToLimeWire(input.Path ?? "", input.JobId, resumeRevision: null, token, revision);
    }

    public Task<LimeWireFile> LimeWireUpload(string path, string? jobId, CancellationToken token) =>
        UploadToLimeWire(path, jobId, resumeRevision: null, token);

    public Task<LimeWireFile> ResumeLimeWireUpload(string revision, CancellationToken token)
    {
        if (revision.Length != 64 || !revision.All(char.IsAsciiHexDigit))
            throw new FormatException(I18n.Diagnostic("The LimeWire intermediate version shall consist of 64 witches.", "51cc0c16ca31"));
        return UploadToLimeWire("", null, revision, token);
    }

    private async Task<LimeWireFile> UploadToLimeWire(string path, string? jobId, string? resumeRevision, CancellationToken token,
        string? expectedRevision = null)
    {
        await limeWireMutation.WaitAsync(token);
        try
        {
            LimeWireSettings? resumedConfig = null;
            LimeWireReviewedSource? reviewed = null;
            if (expectedRevision is not null)
            {
                lock (gate) reviewed = LimeWireUploadSource(state, new(jobId is null ? path : null, jobId));
                path = reviewed.Path;
            }
            else if (resumeRevision is not null)
            {
                lock (gate) resumedConfig = state.LimeWire ?? throw new LimeWireResumeChangedException();
                var stamp = LimeWireStamp(resumedConfig);
                var selected = ReadPendingLimeWireUploads(LimeWireJournal).FirstOrDefault(item =>
                    item.AccountStamp == stamp && LimeWirePendingRevision(resumedConfig, item).Equals(resumeRevision, StringComparison.OrdinalIgnoreCase))
                    ?? throw new LimeWireResumeChangedException();
                if (!CanResumeLimeWireUpload(selected.Checkpoint, DateTimeOffset.UtcNow)) throw new LimeWireResumeChangedException();
                path = selected.Path;
                jobId = selected.JobId;
            }
            else if (jobId is not null)
            {
                lock (gate)
                {
                    var job = state.Jobs.FirstOrDefault(item => item.Id == jobId);
                    if (job?.Status != "Finished") throw new IOException(I18n.Diagnostic("Select a completed download.", "20f3360546fc"));
                    path = job.File;
                }
            }
            path = LocalShareFiles.ValidatePath(Path.GetFullPath(path));
            var source = new FileInfo(path);
            if (!source.Exists) throw new IOException(I18n.Diagnostic("Select an existing file.", "4e107ac16517"));
            await using var reviewedFile = reviewed is null ? null : LocalShareFiles.Open(path);
            string? verifiedSha = null;
            if (reviewed is not null && reviewedFile is not null)
            {
                var checkedFile = await DescribeLimeWireUpload(reviewed, reviewedFile, token);
                if (!checkedFile.Revision.Equals(expectedRevision, StringComparison.OrdinalIgnoreCase)) throw new LimeWireUploadChangedException();
                RequireLimeWireUploadSource(reviewed);
                verifiedSha = checkedFile.Sha256;
            }
            DateTimeOffset startedAt = DateTimeOffset.UtcNow;
            string runId = Guid.NewGuid().ToString("N");
            string lastPhase = "connecting";
            bool reusedCloudFile = false;
            string? contentSha256 = verifiedSha;
            DownloadTransportHop[] openedPath = [];
            lock (gate) limeWireUpload = new("connecting", source.Name, state.LimeWire?.RouteId,
                jobId, 0, source.Length, null, startedAt, null) { RunId = runId };
            try
            {
                var completed = await WithLimeWire(async (client, config, ct) =>
                {
                    if (resumedConfig is not null && resumedConfig != config) throw new LimeWireResumeChangedException();
                    if (reviewed is not null) RequireLimeWireUploadSource(reviewed);
                    Report("connecting", routeId: config.RouteId);
                    string stamp = LimeWireStamp(config);
                    LimeWireFile? file;
                    lock (gate) file = jobId is null || resumeRevision is not null ? null : state.LimeWireFiles.LastOrDefault(item =>
                        item.JobId == jobId && item.AccountStamp == stamp &&
                        (verifiedSha is null || string.Equals(item.ContentSha256 ?? item.Recovery?.Sha256, verifiedSha, StringComparison.OrdinalIgnoreCase)));
                    reusedCloudFile = file is not null;
                    if (file is null)
                    {
                        using var ownership = ClaimLimeWireUpload(LimeWireJournal);
                        var entries = ReadPendingLimeWireUploads(LimeWireJournal);
                        var existing = entries.FirstOrDefault(MatchesSource);
                        if (resumeRevision is not null && (existing is null ||
                            !CanResumeLimeWireUpload(existing.Checkpoint, DateTimeOffset.UtcNow) ||
                            !LimeWirePendingRevision(config, existing).Equals(resumeRevision, StringComparison.OrdinalIgnoreCase)))
                            throw new LimeWireResumeChangedException();
                        var others = entries.Where(item => !MatchesSource(item)).Take(7).ToArray();
                        string id = reviewedFile is not null
                            ? await client.Upload(reviewedFile, source.Name, ct, UploadProgress, existing?.Checkpoint, SaveCheckpoint, Parts, reviewedSha256: verifiedSha)
                            : await client.Upload(path, ct, UploadProgress, existing?.Checkpoint, SaveCheckpoint, Parts, resumeOnly: resumeRevision is not null);
                        contentSha256 ??= existing?.Checkpoint.Sha256;
                        file = new(id, source.Name, path, jobId, null, null, AccountStamp: stamp) { ContentSha256 = contentSha256 };

                        void UploadProgress(string phase, long sent, long total) => Report(phase, bytes: sent, total: total);
                        Report("confirmed-upload", confirmedId: id);
                        SaveLimeWireFile(file);
                        RemoveLimeWireCheckpoint(others);

                        bool MatchesSource(LimeWirePendingUpload item) => SameLimeWireUpload(item, stamp, path);

                        void SaveCheckpoint(LimeWireUploadCheckpoint next)
                        {
                            Storage.WriteProtected<LimeWirePendingUpload[]>(LimeWireJournal,
                                [new(stamp, path, next, DateTimeOffset.UtcNow, jobId), ..others]);
                            contentSha256 = next.Sha256;
                        }

                        void Parts(LimeWirePartsProgress progress)
                        {
                            lock (gate)
                                if (limeWireUpload is { } current)
                                    limeWireUpload = current with
                                    {
                                        ConfirmedParts = progress.Completed, TotalParts = progress.Total, ResumedBytes = progress.ResumedBytes,
                                        ConfirmedBytes = progress.ConfirmedBytes, RetryAt = progress.RetryAt
                                    };
                        }
                    }
                    contentSha256 ??= file.ContentSha256 ?? file.Recovery?.Sha256;
                    if (file.Link is not null && (file.ExpiresAt is null || file.ExpiresAt > DateTimeOffset.UtcNow))
                        return file with { AccountStamp = null };
                    Report("sharing", confirmedId: file.Id);
                    return await ShareLimeWire(client, file, ct);
                }, token, TimeSpan.FromMinutes(30), expectedConfig: reviewed?.Settings,
                    openedPath: route => openedPath = [.. route]);
                Report("finished", confirmedId: completed.Id, finished: true);
                return completed with { UploadRunId = runId };
            }
            catch (LimeWireRecoveryChangedException) when (reviewed is not null)
            {
                Report("failed", finished: true, errorCode: "limewire-upload-revision-changed");
                throw new LimeWireUploadChangedException();
            }
            catch (LimeWireCommitUnknownException)
            {
                Report("confirmation-unknown", finished: true, errorCode: "limewire-commit-unknown");
                throw;
            }
            catch (LimeWireRemoteException error) when (error.RetryAt is not null)
            {
                Report("waiting-upload-part", finished: true, errorCode: "limewire-part-cooldown", retryAt: error.RetryAt);
                throw;
            }
            catch (OperationCanceledException)
            {
                Report(token.IsCancellationRequested ? "cancelled" : "timeout", finished: true);
                throw;
            }
            catch
            {
                Report("failed", finished: true);
                throw;
            }
            finally
            {
                lock (gate)
                    if (limeWireUpload is { FinishedAt: not null } receipt && receipt.RunId == runId)
                        SaveLimeWireUploadReceipt(new(runId, receipt, lastPhase, contentSha256, reusedCloudFile, openedPath));
            }

            void Report(string phase, long? bytes = null, long? total = null, string? confirmedId = null, string? routeId = null, bool finished = false, string? errorCode = null, DateTimeOffset? retryAt = null)
            {
                lock (gate)
                {
                    if (limeWireUpload is not { } previous) return;
                    long transmitted = phase switch
                    {
                        "sending-bytes" => bytes ?? 0,
                        "sending-upload-part" => Math.Max(0, (bytes ?? 0) - previous.ResumedBytes),
                        "confirmed-upload" when lastPhase == "sending-inline" => total ?? 0,
                        _ => 0
                    };
                    long confirmed = phase == "confirmed-upload" ? total ?? previous.TotalBytes ?? 0 : previous.ConfirmedBytes;
                    if (!finished) lastPhase = phase;
                    limeWireUpload = previous with
                    {
                        State = phase, SentFileBytes = Math.Max(transmitted, previous.SentFileBytes), TotalBytes = total ?? previous.TotalBytes,
                        ConfirmedBytes = Math.Max(confirmed, previous.ConfirmedBytes),
                        ConfirmedFileId = confirmedId ?? previous.ConfirmedFileId, RouteId = routeId ?? previous.RouteId,
                        FinishedAt = finished ? DateTimeOffset.UtcNow : null, ErrorCode = errorCode, RetryAt = retryAt ?? previous.RetryAt
                    };
                }
            }
        }
        finally { limeWireMutation.Release(); }
    }

    private void RequireLimeWireUploadSource(LimeWireReviewedSource reviewed)
    {
        lock (gate)
        {
            if (LimeWireUploadSource(state, new(reviewed.JobId is null ? reviewed.Path : null, reviewed.JobId)) != reviewed)
                throw new LimeWireUploadChangedException();
        }
    }

    private static FileStream ClaimLimeWireUpload(string journal)
    {
        try { return new(journal + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
        catch (IOException) { throw new IOException(I18n.Diagnostic("A LimeWire upload is already running or the intermediate status is blocked.", "f4337dda7f75")); }
    }

    private static LimeWirePendingUpload[] ReadPendingLimeWireUploads(string journal)
    {
        var properties = new FileInfo(journal);
        if (!properties.Exists) return [];
        if (properties.Length > 32 * 1024 * 1024) throw new IOException(I18n.Diagnostic("The LimeWire upload intermediate is too large.", "da932750578e"));
        var entries = Storage.ReadProtected<LimeWirePendingUpload[]>(journal) ?? [];
        var now = DateTimeOffset.UtcNow;
        return entries.Where(item => item?.Checkpoint is not null &&
                (item.Checkpoint.FinalFileId is not null || item.Checkpoint.CommitStartedAt is not null ||
                    item.Checkpoint.ExpiresAt is null || item.Checkpoint.ExpiresAt > now))
            .OrderByDescending(item => item.UpdatedAt).Take(8).ToArray();
    }

    private static bool SameLimeWireUpload(LimeWirePendingUpload item, string accountStamp, string path) =>
        item.AccountStamp == accountStamp && item.Path.Equals(path, StringComparison.OrdinalIgnoreCase);

    private static void RemoveLimeWireCheckpoint(LimeWirePendingUpload[] others)
    {
        try
        {
            if (others.Length == 0) File.Delete(LimeWireJournal);
            else Storage.WriteProtected(LimeWireJournal, others);
        }
        catch (Exception cleanup) when (cleanup is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        { System.Diagnostics.Debug.WriteLine(cleanup); }
    }

    public LimeWirePendingView[] LimeWirePendingUploads()
    {
        LimeWireSettings? config;
        lock (gate) config = state.LimeWire;
        return DescribeLimeWirePending(config);
    }

    internal static LimeWirePendingView[] SavedLimeWirePendingUploads() => DescribeLimeWirePending(Storage.Read().LimeWire);

    private static LimeWirePendingView[] DescribeLimeWirePending(LimeWireSettings? config)
    {
        if (config is null) return [];
        var stamp = LimeWireStamp(config);
        var now = DateTimeOffset.UtcNow;
        return ReadPendingLimeWireUploads(LimeWireJournal).Where(item => item.AccountStamp == stamp).Select(item =>
        {
            var data = item.Checkpoint;
            int count = data.Parts.Length;
            long bytes = count == 0 || data.PartSize <= 0 ? 0 : count > data.Length / data.PartSize ? data.Length : count * data.PartSize;
            string state = data.FinalFileId is not null ? "confirmed" : data.CommitStartedAt is not null ? "confirmation-unknown" :
                data.RetryAt > now ? "waiting" : "resumable";
            return new LimeWirePendingView(Path.GetFileName(item.Path), item.JobId, state, data.Length, bytes, count,
                item.UpdatedAt, data.ExpiresAt, data.RetryAt)
            {
                Mode = data.Mode,
                TotalParts = data.PartSize > 0 && data.Length > 0 && 1 + (data.Length - 1) / data.PartSize <= int.MaxValue
                    ? (int)(1 + (data.Length - 1) / data.PartSize) : null,
                ResumeRevision = CanResumeLimeWireUpload(data, now) ? LimeWirePendingRevision(config, item) : null
            };
        }).ToArray();
    }

    private static bool CanResumeLimeWireUpload(LimeWireUploadCheckpoint data, DateTimeOffset now) =>
        data.FinalFileId is not null || data.CommitStartedAt is null && data.Mode is ("signed" or "multipart") &&
        (data.ExpiresAt is null || data.ExpiresAt > now) && (data.RetryAt is null || data.RetryAt <= now);

    private static string LimeWirePendingRevision(LimeWireSettings config, LimeWirePendingUpload item) =>
        Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new { config.RouteId, Pending = item }, Storage.Json)));

    public LimeWireRecoveryPreview PreviewLimeWireRecovery(string originalPath, string fileId)
    {
        LimeWireSettings? config;
        lock (gate) config = state.LimeWire;
        return PreviewLimeWireRecovery(config, originalPath, fileId);
    }

    internal static LimeWireRecoveryPreview PreviewSavedLimeWireRecovery(string originalPath, string fileId) =>
        PreviewLimeWireRecovery(Storage.Read().LimeWire, originalPath, fileId);

    private static LimeWireRecoveryPreview PreviewLimeWireRecovery(LimeWireSettings? config, string path, string fileId)
    {
        if (config is null) throw new IOException(I18n.Diagnostic("Set up LimeWire first with agent key and a fixed connection.", "88fcf40b80f5"));
        var selected = LocalShareFiles.ValidateVolumePath(path);
        if (!LimeWireClient.ValidCloudId(fileId)) throw new FormatException(I18n.Diagnostic("Invalid LimeWire file ID.", "3b658d4dbee0"));
        return BuildLimeWireRecovery(ReadPendingLimeWireUploads(LimeWireJournal), config, selected, fileId).Preview;
    }

    private static (LimeWireRecoveryPreview Preview, LimeWirePendingUpload Pending) BuildLimeWireRecovery(
        LimeWirePendingUpload[] entries, LimeWireSettings config, string path, string fileId, string? expectedRevision = null)
    {
        var stamp = LimeWireStamp(config);
        var pending = entries.FirstOrDefault(item => SameLimeWireUpload(item, stamp, path));
        if (pending?.Checkpoint is not { CommitStartedAt: { } started } checkpoint ||
            checkpoint.FinalFileId is { } confirmed && confirmed != fileId)
        {
            if (expectedRevision is not null) throw new LimeWireRecoveryChangedException();
            throw new IOException(I18n.Diagnostic("For this local file path, no suitable upload awaits a cloud confirmation.", "b74b2568483a"));
        }
        var revision = Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
        { stamp, config.RouteId, pending.Path, pending.JobId, checkpoint.UploadId, checkpoint.Mode, checkpoint.Length, checkpoint.Sha256,
            checkpoint.FinalFileId, started, fileId }, Storage.Json)));
        if (expectedRevision is not null && !revision.Equals(expectedRevision, StringComparison.OrdinalIgnoreCase))
            throw new LimeWireRecoveryChangedException();
        return (new(Path.GetFileName(path), fileId, config.RouteId, checkpoint.Length, checkpoint.Sha256, started, revision), pending);
    }

    public async Task<LimeWireFile> RecoverLimeWireUpload(string originalPath, string fileId, CancellationToken token, string? expectedRevision = null)
    {
        originalPath = ReviewLimeWireRecoveryInput(originalPath, fileId, expectedRevision);
        await limeWireMutation.WaitAsync(token);
        try
        {
            LimeWireSettings config;
            lock (gate)
            {
                config = state.LimeWire ?? throw new IOException(I18n.Diagnostic("Set up LimeWire first with agent key and a fixed connection.", "88fcf40b80f5"));
                if (expectedRevision is not null && FindLimeWireRecoveryReplay(state, config, originalPath, fileId, expectedRevision) is { } replay)
                    return replay;
            }
            using var ownership = ClaimLimeWireUpload(LimeWireJournal);
            var entries = ReadPendingLimeWireUploads(LimeWireJournal);
            var (preview, pending) = BuildLimeWireRecovery(entries, config, originalPath, fileId, expectedRevision);
            return await WithLimeWire(async (client, currentSettings, ct) =>
            {
                _ = FindLimeWireFile(fileId, currentSettings);
                await client.VerifyCloudBytes(fileId, preview.Size, preview.Sha256, ct);
                ct.ThrowIfCancellationRequested();
                LimeWireFile file;
                var stamp = pending.AccountStamp;
                lock (gate)
                {
                    if (state.LimeWire != config) throw new LimeWireRecoveryChangedException();
                    var current = state.LimeWireFiles.FirstOrDefault(item => item.Id == fileId && item.AccountStamp == stamp);
                    file = new(fileId, preview.FileName, originalPath, pending.JobId, current?.Link,
                        current?.ExpiresAt, current?.LinkCode, stamp)
                    { Recovery = new(preview.Size, preview.Sha256, DateTimeOffset.UtcNow, preview.RouteId) { Revision = preview.Revision } };
                    SaveLimeWireFile(file);
                }
                RemoveLimeWireCheckpoint(entries.Where(item => !SameLimeWireUpload(item, stamp, originalPath)).ToArray());
                return file with { AccountStamp = null };
            }, token, TimeSpan.FromMinutes(5), config);
        }
        finally { limeWireMutation.Release(); }
    }

    internal static LimeWireFile? SavedLimeWireRecoveryReplay(string path, string fileId, string revision)
    {
        path = ReviewLimeWireRecoveryInput(path, fileId, revision);
        var saved = Storage.Read();
        return saved.LimeWire is { } config ? FindLimeWireRecoveryReplay(saved, config, path, fileId, revision) : null;
    }

    private static string ReviewLimeWireRecoveryInput(string path, string fileId, string? revision)
    {
        path = LocalShareFiles.ValidateVolumePath(path);
        if (!LimeWireClient.ValidCloudId(fileId)) throw new FormatException(I18n.Diagnostic("Invalid LimeWire file ID.", "3b658d4dbee0"));
        if (revision is not null && (revision.Length != 64 || !revision.All(Uri.IsHexDigit)))
            throw new FormatException(I18n.Diagnostic("The revision of the LimeWire matching must contain 64 witch characters.", "eb69e9a7dbaa"));
        return path;
    }

    private static LimeWireFile? FindLimeWireRecoveryReplay(State saved, LimeWireSettings config, string path, string fileId, string revision)
    {
        string stamp = LimeWireStamp(config);
        var file = saved.LimeWireFiles.FirstOrDefault(candidate => candidate.Id == fileId && candidate.AccountStamp == stamp &&
            candidate.LocalPath.Equals(path, StringComparison.OrdinalIgnoreCase) &&
            candidate.Recovery is { Revision: { } reviewed } receipt && receipt.RouteId == config.RouteId &&
            reviewed.Equals(revision, StringComparison.OrdinalIgnoreCase));
        return file is null ? null : file with { AccountStamp = null, ReplayedReceipt = true };
    }

    public async Task<LimeWireFile> LimeWireShare(string id, CancellationToken token)
    {
        await limeWireMutation.WaitAsync(token);
        try { return await WithLimeWire((client, config, ct) => ShareLimeWire(client, FindLimeWireFile(id, config), ct), token); }
        finally { limeWireMutation.Release(); }
    }

    private async Task<LimeWireFile> ShareLimeWire(LimeWireClient client, LimeWireFile file, CancellationToken token)
    {
        var shared = await client.Share(file.Id, token);
        var link = LimeWireClient.SecureUrl(LimeWireClient.Read(shared, "share_url", "shareUrl", "url", "link")).AbsoluteUri;
        var code = LimeWireClient.Read(shared, "share_code", "shareCode", "code");
        var saved = file with { Link = link, ExpiresAt = LimeWireClient.ReadExpiry(shared), LinkCode = code };
        SaveLimeWireFile(saved);
        return saved with { AccountStamp = null };
    }

    public async Task<object> LimeWireDelete(string id, CancellationToken token)
    {
        await limeWireMutation.WaitAsync(token);
        try
        {
            return await WithLimeWire<object>(async (client, config, ct) =>
            {
                var file = FindLimeWireFile(id, config);
                await client.Delete(file.Id, ct);
                lock (gate)
                {
                    state.LimeWireFiles.RemoveAll(item => item.Id == file.Id && item.AccountStamp == file.AccountStamp);
                    Storage.Save(state);
                }
                return new { deleted = file.Id };
            }, token);
        }
        finally { limeWireMutation.Release(); }
    }

    public Task<object> LimeWireDownload(string id, CancellationToken token) => WithLimeWire(async (client, config, ct) =>
    {
        var file = FindLimeWireFile(id, config);
        var download = await client.Download(file.Id, ct);
        var url = LimeWireClient.SecureUrl(LimeWireClient.Read(download, "download_url", "downloadUrl", "presigned_url", "presignedUrl", "url", "link"));
        return AddVia(config.RouteId, [url.AbsoluteUri]);
    }, token);

    private LimeWireFile FindLimeWireFile(string id, LimeWireSettings config)
    {
        if (id.Length is 0 or > 256 || id.Any(char.IsControl)) throw new FormatException(I18n.Diagnostic("Invalid LimeWire file ID.", "3b658d4dbee0"));
        var stamp = LimeWireStamp(config);
        lock (gate)
        {
            var file = state.LimeWireFiles.FirstOrDefault(item => item.Id == id && item.AccountStamp == stamp);
            if (file is not null) return file;
            if (state.LimeWireFiles.Any(item => item.Id == id)) throw new IOException(I18n.Diagnostic("This entry belongs to another LimeWire key.", "3ae04a3c78d5"));
            return new(id, id, "", null, null, null, AccountStamp: stamp);
        }
    }

    private void SaveLimeWireFile(LimeWireFile file)
    {
        lock (gate)
        {
            var previous = state.LimeWireFiles;
            state.LimeWireFiles = [.. previous.Where(item => item.Id != file.Id || item.AccountStamp != file.AccountStamp), file];
            try { Storage.Save(state); }
            catch { state.LimeWireFiles = previous; throw; }
        }
    }

    private Task<T> WithLimeWire<T>(Func<LimeWireClient, LimeWireSettings, CancellationToken, Task<T>> action,
        CancellationToken token, TimeSpan? timeLimit = null, LimeWireSettings? expectedConfig = null,
        Action<DownloadTransportHop[]>? openedPath = null)
    {
        LimeWireSettings config;
        lock (gate)
        {
            config = state.LimeWire ?? throw new IOException(I18n.Diagnostic("Set up LimeWire first with agent key and a fixed connection.", "88fcf40b80f5"));
            if (expectedConfig is not null && config != expectedConfig) throw new LimeWireRecoveryChangedException();
        }
        return ThroughService(LimeWireClient.Endpoint, async (http, _, ct) =>
        {
            var client = new LimeWireClient(http, config.Key);
            await client.Initialize(ct);
            return await action(client, config, ct);
        }, token, config.RouteId, timeLimit, openedPath: openedPath);
    }

    private static string LimeWireStamp(LimeWireSettings config) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(config.Key)));
}
