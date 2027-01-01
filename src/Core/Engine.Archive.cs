using System.Security.Cryptography;
using System.Text.Json;

namespace MultiTunnelDL.Core;

public sealed record ArchiveAutomationSettings(bool Enabled, bool AdditionalFormats, bool SplitZip, bool NestedZip = false);
public sealed record ArchiveAutomationUpdate(bool? Enabled = null, bool? AdditionalFormats = null, bool? SplitZip = null, bool? NestedZip = null);
public sealed record ArchivePreviewInput(string? Path, ArchiveExtractOptions? Options = null, int Offset = 0, int Limit = 100,
    bool UseSavedPasswords = false, string? PasswordFile = null, string? ExpectedRevision = null);
public sealed record ArchiveExtractInput(string? Path, string? ExpectedRevision, ArchiveExtractOptions? Options = null,
    bool UseSavedPasswords = false, string? PasswordFile = null);
public sealed record ArchiveTaskPolicy(bool Enabled, bool AdditionalFormats, bool SplitZip, string? Folder, bool NestedZip = false);
public sealed record ArchiveRetryVolume(string Path, long Bytes, DateTimeOffset ModifiedAt);
public sealed record ArchiveRetryGroup(string Input, ArchiveRetryVolume[] Volumes);
public sealed record ArchiveTaskPlan(string Id, bool CanRetry, string[] Inputs, ArchiveExtractOptions Options,
    bool VerifyExistingFiles, string OutputRoot)
{
    public string[] Volumes { get; init; } = [];
    public ArchiveRetryGroup[] Groups { get; init; } = [];
    public string? Revision { get; init; }
    public string? Blocker { get; init; }
    public string[] PreviousOutputFolders { get; init; } = [];
}
public sealed class ArchiveRetryRevisionException(string? currentRevision = null, string? archiveName = null) : IOException(
    (archiveName is null ? "" : archiveName + " · ") +
    "Archive parts or unpacking options have changed since the preview.")
{
    public string? CurrentRevision { get; } = currentRevision;
    public string? ArchiveName { get; } = archiveName;
}
public sealed record ArchiveTaskProgress(int CompletedArchives, int TotalArchives, int Files, long WrittenBytes, string? CurrentArchive)
{
    public int VerifiedExistingFiles { get; init; }
    public int SkippedFiles { get; init; }
}
public sealed record ArchiveInputReceipt(string Name, string Outcome, string? OutputFolder, int WrittenFiles,
    int VerifiedExistingFiles, int SkippedFiles, long WrittenBytes, DateTimeOffset FinishedAt)
{
    [System.Text.Json.Serialization.JsonInclude]
    internal string[]? SourceDigests {get;init;}
    public int? GroupNumber { get; init; }
    public int? ReviewedVolumes { get; init; }
    public long? ReviewedVolumeBytes { get; init; }
    public string? FailureCode { get; init; }
}

public sealed record ArchiveTaskStatus(string Status, string? Folder = null, string? Error = null, int? Files = null)
{
    public ArchiveTaskProgress? Progress { get; init; }
    public string? FailureCode { get; init; }
    public string[]? OutputFolders { get; init; }
    public ArchiveInputReceipt[] InputReceipts { get; init; } = [];
    public int EarlierInputReceipts { get; init; }
    public string? AttemptId { get; init; }
    public string? PreviousAttemptId { get; init; }
    public string? DownloadTransportRunId { get; init; }
    public string? UsenetAttemptId { get; init; }
    public string? ReviewedRevision { get; init; }
    public DateTimeOffset? QueuedAt { get; init; }
    public DateTimeOffset? StartedAt { get; init; }
    public DateTimeOffset? CheckpointedAt { get; init; }
    public DateTimeOffset? FinishedAt { get; init; }

    internal ArchiveTaskStatus Copy() => this with { OutputFolders = OutputFolders?.ToArray(), InputReceipts = InputReceipts.Select(r=>r with {SourceDigests=null}).ToArray() };
}
public sealed record ArchiveTaskView(string Id, ArchiveTaskStatus? Archive, ArchiveTaskPolicy Policy, bool CanStop, bool CanRetry, bool Stopping)
{
    public ArchiveTaskStatus[] PreviousAttempts { get; init; } = [];
}

public sealed partial class Engine
{
    private sealed record ActiveArchive(Task Work, CancellationTokenSource Stop);
    private sealed record PlannedArchive(DownloadItem Job, string[] Inputs, ArchiveExtractOptions Options, string[] Passwords,
        string? Password, ArchiveVolumeStamp[]? ReviewedVolumes);
    private sealed record ArchiveVolumeStamp(string Path, long Bytes, long Modified, long Created, string SampleSha256);
    private sealed class ArchiveReadLease : IDisposable
    {
        private readonly List<FileStream> held = [];

        internal async Task<string[]> HashInputs(CancellationToken token)
        {
            var hashes=new List<string>();
            foreach(var volume in held)
            {
                volume.Position=0;
                hashes.Add(ContentFiles.Hex(await SHA256.HashDataAsync(volume,token).ConfigureAwait(false)));
            }
            return hashes.ToArray();
        }

        internal ArchiveVolumeStamp[] Stamps(string input) => ArchiveExtraction.RetryVolumePaths(input).Select(path =>
        {
            var stream = LocalShareFiles.Open(path);
            held.Add(stream);
            return StampArchiveVolume(stream);
        }).ToArray();

        public void Dispose()
        {
            foreach (var stream in held) stream.Dispose();
        }
    }
    private sealed class ExtractionProgress(Action<int, long> callback) : IProgress<(int Files, long Bytes)>
    {
        public void Report((int Files, long Bytes) value) => callback(value.Files, value.Bytes);
    }
    private readonly Dictionary<string, ActiveArchive> activeArchives = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim archiveSlot = new(1);
    private readonly HashSet<Task<ArchiveExtractResult>> manualArchiveWork = [];

    public bool AutomaticZipExtraction()
    {
        lock (gate) return state.AutoExtractZip;
    }

    public ArchiveExtractOptions ArchiveOptions()
    {
        lock (gate) return (state.ArchiveOptions ?? new()) with { Excludes = state.ArchiveOptions?.Excludes?.ToArray() };
    }

    public string[] ArchivePasswords()
    {
        lock (gate) return state.ArchivePasswords.ToArray();
    }

    public void SaveArchivePasswords(IEnumerable<string> passwords)
    {
        var values = ValidArchivePasswords(passwords);
        lock (gate)
        {
            var previous = state.ArchivePasswords;
            state.ArchivePasswords = [.. values];
            try { Storage.Save(state); }
            catch { state.ArchivePasswords = previous; throw; }
        }
    }

    internal static string[] ValidArchivePasswords(IEnumerable<string> passwords)
    {
        var values = passwords.Take(31).ToArray();
        if (values.Length > 30 || values.Any(value => string.IsNullOrEmpty(value) || value.Length > 512 || value.Any(char.IsControl)))
            throw new FormatException(I18n.Diagnostic("The list contains up to 30 single-line passwords with a maximum of 512 characters.", "7b0ba2894091"));
        return values.Distinct(StringComparer.Ordinal).ToArray();
    }

    public bool UseSavedArchivePasswords()
    {
        lock (gate) return state.UseSavedArchivePasswords;
    }

    public bool AutomaticAdditionalArchiveFormats()
    {
        lock (gate) return state.AutoExtractAdditionalArchiveFormats;
    }

    public static ArchiveAutomationSettings GetSavedArchiveAutomation()
    {
        var saved = Storage.Read();
        return new(saved.AutoExtractZip, saved.AutoExtractAdditionalArchiveFormats, saved.AutoExtractSplitZip, saved.ArchiveOptions?.ExtractNestedZip == true);
    }

    public ArchiveAutomationSettings UpdateArchiveAutomation(ArchiveAutomationUpdate update) =>
        SetArchiveAutomation(update.Enabled, update.AdditionalFormats, update.SplitZip, update.NestedZip);

    public ArchiveAutomationSettings ArchiveAutomation()
    {
        lock (gate) return new(state.AutoExtractZip, state.AutoExtractAdditionalArchiveFormats, state.AutoExtractSplitZip,
            state.ArchiveOptions?.ExtractNestedZip == true);
    }

    public ArchiveAutomationSettings SetArchiveAutomation(bool? enabled, bool? additionalFormats, bool? splitZip, bool? nestedZip = null)
    {
        lock (gate)
        {
            var options = state.ArchiveOptions ?? new();
            if (nestedZip is bool allowNested) options = options with { ExtractNestedZip = allowNested };
            SaveArchiveOptions(options, enabled, additionalFormats: additionalFormats, splitZip: splitZip);
            return ArchiveAutomation();
        }
    }

    public void SaveArchiveOptions(ArchiveExtractOptions options, bool? automatic = null, bool? useSavedPasswords = null,
        bool? additionalFormats = null, bool? splitZip = null)
    {
        _ = ArchiveExtraction.Validate(options);
        lock (gate)
        {
            var previous = state.ArchiveOptions;
            var previousAutomatic = state.AutoExtractZip;
            var previousPasswordOption = state.UseSavedArchivePasswords;
            var previousFormats = state.AutoExtractAdditionalArchiveFormats;
            var previousSplitZip = state.AutoExtractSplitZip;
            state.ArchiveOptions = options with { Excludes = options.Excludes?.ToArray() };
            if (automatic is bool enabled) state.AutoExtractZip = enabled;
            if (useSavedPasswords is bool enabledPasswords) state.UseSavedArchivePasswords = enabledPasswords;
            if (additionalFormats is bool enabledFormats) state.AutoExtractAdditionalArchiveFormats = enabledFormats;
            if (splitZip is bool enabledSplit) state.AutoExtractSplitZip = enabledSplit;
            try { Storage.Save(state); }
            catch
            {
                state.ArchiveOptions = previous;
                state.AutoExtractZip = previousAutomatic;
                state.UseSavedArchivePasswords = previousPasswordOption;
                state.AutoExtractAdditionalArchiveFormats = previousFormats;
                state.AutoExtractSplitZip = previousSplitZip;
                throw;
            }
        }
    }

    public static Task<ArchiveExtractionPreview> PreviewSavedArchive(string json, CancellationToken token)
    {
        var input = Commands.ParseOptions<ArchivePreviewInput>(json);
        var saved = Storage.Read();
        return PreviewArchive(input, input.Options ?? saved.ArchiveOptions ?? new(),
            input.UseSavedPasswords ? saved.ArchivePasswords : [], token);
    }

    public Task<ArchiveExtractionPreview> PreviewLocalArchive(ArchivePreviewInput input, CancellationToken token)
    {
        ArchiveExtractOptions options;
        string[] passwords;
        lock (gate)
        {
            options = input.Options ?? state.ArchiveOptions ?? new();
            passwords = input.UseSavedPasswords ? state.ArchivePasswords.ToArray() : [];
        }
        return PreviewArchive(input, options, passwords, token);
    }

    private static async Task<ArchiveExtractionPreview> PreviewArchive(ArchivePreviewInput input, ArchiveExtractOptions options,
        IEnumerable<string> passwords, CancellationToken token)
    {
        var source = input.Path ?? throw new FormatException(I18n.Diagnostic("Select a local archive for preview.", "f0310fb12631"));
        string? password = input.PasswordFile is { } file ? await ReadArchivePassword(file, token) : null;
        return await ArchiveExtraction.Preview(source, options, token, input.Offset, input.Limit, password, passwords, input.ExpectedRevision);
    }

    internal static async Task<ArchiveExtractResult> ExtractSavedArchive(ArchiveExtractInput input, CancellationToken token)
    {
        var saved = Storage.Read();
        var (archive, revision, password) = await ReadReviewedArchive(input, token);
        return await ArchiveExtraction.Extract(archive, input.Options ?? saved.ArchiveOptions ?? new(), token,
            password: password, savedPasswords: input.UseSavedPasswords ? saved.ArchivePasswords : [], expectedRevision: revision);
    }

    public async Task<ArchiveExtractResult> ExtractLocalArchive(ArchiveExtractInput input, CancellationToken token)
    {
        ArchiveExtractOptions options;
        string[] passwords;
        lock (gate)
        {
            options = input.Options ?? state.ArchiveOptions ?? new();
            passwords = input.UseSavedPasswords ? state.ArchivePasswords.ToArray() : [];
        }
        var (archive, revision, password) = await ReadReviewedArchive(input, token);
        return await ExtractReviewedArchive(archive, options, revision, token, password, passwords);
    }

    private static async Task<(string Archive, string Revision, string? Password)> ReadReviewedArchive(
        ArchiveExtractInput input, CancellationToken token)
    {
        var archive = LocalShareFiles.ValidatePath(input.Path ?? throw new FormatException(I18n.Diagnostic("Select a local archive.", "fec3937fbe66")));
        var revision = input.ExpectedRevision ?? throw new FormatException(I18n.Diagnostic("Specify the revision from the archive preview.", "26bc29db7ab3"));
        string? password = input.PasswordFile is { } file ? await ReadArchivePassword(file, token) : null;
        return (archive, revision, password);
    }

    public async Task<ArchiveExtractResult> ExtractReviewedArchive(string path, ArchiveExtractOptions options, string? revision,
        CancellationToken token, string? password = null, IEnumerable<string>? savedPasswords = null,
        IProgress<(int Files, long Bytes)>? progress = null)
    {
        Task<ArchiveExtractResult> work;
        lock (gate)
        {
            lifetime.Token.ThrowIfCancellationRequested();
            token.ThrowIfCancellationRequested();
            work = Task.Run(ExtractReviewed, token);
            manualArchiveWork.Add(work);
        }
        try { return await work; }
        finally { lock (gate) manualArchiveWork.Remove(work); }

        async Task<ArchiveExtractResult> ExtractReviewed()
        {
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token, token);
            await archiveSlot.WaitAsync(stop.Token);
            try { return await ArchiveExtraction.Extract(path, options, stop.Token, progress, password, savedPasswords, revision); }
            finally { archiveSlot.Release(); }
        }
    }

    internal static async Task<string> ReadArchivePassword(string path, CancellationToken token)
    {
        await using var stream = LocalShareFiles.Open(path);
        var text = new System.Text.UTF8Encoding(false, true).GetString(await Torrent.ReadBounded(stream, 2048, token));
        return ValidArchivePasswords([text.TrimStart('\uFEFF').TrimEnd('\r', '\n')]).Single();
    }

    public static ArchiveTaskView GetSavedArchiveWorkStatus(string id)
    {
        var state = Storage.Read();
        var job = state.Jobs.Find(item => item.Id == id) ?? throw new FormatException(I18n.Diagnostic("Unknown download ID.", "0299654def61"));
        job = DescribeSavedJob(job);
        return new(id, job.Archive?.Copy(), ArchivePolicyFor(job, state), false, CanRetryArchive(job, active: false), false)
        { PreviousAttempts = CopyArchiveHistory(job) };
    }

    public ArchiveTaskView ArchiveWorkStatus(string id)
    {
        lock (gate)
        {
            var job = state.Jobs.Find(item => item.Id == id) ?? throw new FormatException(I18n.Diagnostic("Unknown download ID.", "0299654def61"));
            var active = activeArchives.GetValueOrDefault(id);
            bool stopping = active?.Stop.IsCancellationRequested == true;
            return new(id, job.Archive?.Copy(), ArchivePolicyFor(job), active is not null && !stopping, CanRetryArchive(job), stopping)
            { PreviousAttempts = CopyArchiveHistory(job) };
        }
    }

    private static ArchiveTaskStatus[] CopyArchiveHistory(DownloadItem job) =>
        (job.ArchiveHistory ?? []).Select(attempt => attempt.Copy()).ToArray();

    public ArchiveTaskStatus ArchiveAttemptReceipt(string taskId, string attemptId)
    {
        lock (gate) return FindArchiveAttempt(state, taskId, attemptId, offline: false);
    }

    internal static ArchiveTaskStatus SavedArchiveAttemptReceipt(string taskId, string attemptId) =>
        FindArchiveAttempt(Storage.Read(), taskId, attemptId, offline: true);

    private static ArchiveTaskStatus FindArchiveAttempt(State snapshot, string taskId, string attemptId, bool offline)
    {
        if (!Guid.TryParseExact(attemptId, "N", out var key)) throw new FormatException(I18n.Diagnostic("Enter the unpacking test identifier.", "19ea6faf231d"));
        var job = snapshot.Jobs.Find(item => item.Id == taskId) ?? throw new FileNotFoundException(I18n.Diagnostic("The download order was not found.", "d36f20ee077f"));
        if (offline) job = DescribeSavedJob(job);
        string id = key.ToString("N");
        if (job.Archive is { } current && current.AttemptId == id) return current.Copy();
        return job.ArchiveHistory?.FirstOrDefault(attempt => attempt.AttemptId == id)?.Copy() ??
            throw new FileNotFoundException(I18n.Diagnostic("The unpacking attempt is not stored for this order.", "e039d0f3091d"));
    }

    public ArchiveTaskPlan PreviewArchiveWork(string id)
    {
        lock (gate)
        {
            var job = state.Jobs.Find(item => item.Id == id) ?? throw new FormatException(I18n.Diagnostic("Unknown download ID.", "0299654def61"));
            return DescribeArchiveWork(state, job, activeArchives.ContainsKey(id));
        }
    }

    internal static ArchiveTaskPlan PreviewSavedArchiveWork(string id)
    {
        var snapshot = Storage.Read();
        var job = snapshot.Jobs.Find(item => item.Id == id) ?? throw new FormatException(I18n.Diagnostic("Unknown download ID.", "0299654def61"));
        return DescribeArchiveWork(snapshot, DescribeSavedJob(job), active: false);
    }

    private static ArchiveTaskPlan DescribeArchiveWork(State snapshot, DownloadItem job, bool active)
    {
        if (job.Status != "Finished" || job.File.Length == 0)
            throw new FormatException(I18n.Diagnostic("Choose a finished download with a local output path.", "af112769d0a9"));
        var options = ArchiveOptionsForWork(snapshot, job, retry: true).Run;
        string[] inputs = [];
        var root = ArchiveRetryRoot(job, options);
        try
        {
            inputs = ArchiveInputs(job, ArchivePolicyFor(job, snapshot), retry: true);
            var plan = new ArchiveTaskPlan(job.Id, CanRetryArchive(job, active), inputs, options, options.VerifyExistingFiles, root)
            { PreviousOutputFolders = job.Archive?.OutputFolders?.ToArray() ?? [] };
            if (!plan.CanRetry) return plan;
            if (inputs.Length == 0) return plan with { CanRetry = false, Blocker = "The archive files were not found." };
            var groups = inputs.Select(input => (Input: input, Parts: ArchiveStampsForInput(input))).ToArray();
            var volumes = groups.SelectMany(group => group.Parts).DistinctBy(volume => volume.Path, StringComparer.OrdinalIgnoreCase).ToArray();
            return plan with
            {
                Groups = groups.Select(group => new ArchiveRetryGroup(group.Input, group.Parts.Select(volume =>
                    new ArchiveRetryVolume(volume.Path, volume.Bytes, new DateTimeOffset(volume.Modified, TimeSpan.Zero))).ToArray())).ToArray(),
                Volumes = volumes.Select(volume => volume.Path).ToArray(), Revision = ArchiveRetryRevision(plan, volumes)
            };
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or FormatException)
        {
            return new(job.Id, false, inputs, options, options.VerifyExistingFiles, root)
            { Blocker = error.Message, PreviousOutputFolders = job.Archive?.OutputFolders?.ToArray() ?? [] };
        }
    }

    private static string ArchiveRetryRoot(DownloadItem job, ArchiveExtractOptions options) =>
        options.Folder ?? (Directory.Exists(job.File) ? job.File : Path.GetDirectoryName(job.File)) ?? job.File;

    private static ArchiveVolumeStamp[] ArchiveRetryVolumes(string[] inputs) => inputs.SelectMany(ArchiveStampsForInput)
        .DistinctBy(volume => volume.Path, StringComparer.OrdinalIgnoreCase).ToArray();

    private static ArchiveVolumeStamp[] ArchiveStampsForInput(string input)
    {
        using var lease = new ArchiveReadLease();
        return lease.Stamps(input);
    }

    private static ArchiveVolumeStamp StampArchiveVolume(FileStream stream)
    {
        var file = new FileInfo(stream.Name);
        long length = stream.Length;
        var stamp = new ArchiveVolumeStamp(file.FullName, length, file.LastWriteTimeUtc.Ticks, file.CreationTimeUtc.Ticks, LocalShareFiles.SampleSha256(stream));
        file.Refresh();
        if (!file.Exists || file.Length != length || file.LastWriteTimeUtc.Ticks != stamp.Modified || file.CreationTimeUtc.Ticks != stamp.Created)
            throw new IOException($"{I18n.Diagnostic("The archive part was changed during the preview:", "00b18a8d8c01")} {file.Name}");
        return stamp;
    }

    private static ArchiveVolumeStamp[] ReviewedArchiveStamps(string input, ArchiveReadLease? lease = null)
    {
        try { return lease is null ? ArchiveStampsForInput(input) : lease.Stamps(input); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or FormatException)
        { throw new ArchiveRetryRevisionException(archiveName: Path.GetFileName(input)); }
    }

    private static string ArchiveRetryRevision(ArchiveTaskPlan plan, ArchiveVolumeStamp[] volumes) =>
        Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
        {
            plan.Id, plan.Inputs, plan.OutputRoot, plan.Options, plan.VerifyExistingFiles, Volumes = volumes
        }, Storage.Json)));

    public ArchiveTaskView ChangeArchiveWork(string id, string action, string? password = null, string? expectedRevision = null)
    {
        if (expectedRevision is not null && action != "retry") throw new FormatException(I18n.Diagnostic("A preview is only valid when repeating.", "5c7866ee3abb"));
        lock (gate)
        {
            switch (action)
            {
                case "stop": StopArchiveTask(id); break;
                case "retry": RetryArchiveTask(id, password, expectedRevision); break;
                default: throw new FormatException(I18n.Diagnostic("Select stop or retry for archive post-processing.", "35d5ca901f6d"));
            }
            return ArchiveWorkStatus(id);
        }
    }

    public void StopArchiveTask(string id)
    {
        lock (gate)
        {
            if (!activeArchives.TryGetValue(id, out var archive))
                throw new FormatException(I18n.Diagnostic("There is no automatic unpacking for this job.", "41f15f8e8f46"));
            archive.Stop.Cancel();
        }
    }

    private static ArchiveTaskStatus InterruptedArchive(ArchiveTaskStatus archive) =>
        archive with { Status = "cancelled", Error = "Unpacking was interrupted at the end." };

    private bool CanRetryArchive(DownloadItem job) => CanRetryArchive(job, activeArchives.ContainsKey(job.Id));

    private static bool CanRetryArchive(DownloadItem job, bool active) => !active &&
        job is { Status: "Finished", Archive.Status: "failed" or "password" or "cancelled" } && job.File.Length != 0;

    public void RetryArchiveTask(string id, string? password = null, string? expectedRevision = null)
    {
        if (!string.IsNullOrEmpty(password)) _ = ValidArchivePasswords([password]);
        if (expectedRevision is not null && (expectedRevision.Length != 64 || !expectedRevision.All(char.IsAsciiHexDigit)))
            throw new FormatException(I18n.Diagnostic("The unpacking preview shall consist of 64 witch marks.", "0f17582bf0f2"));
        lock (gate)
        {
            var job = state.Jobs.Find(item => item.Id == id) ?? throw new FormatException(I18n.Diagnostic("Unknown download ID.", "0299654def61"));
            if (!CanRetryArchive(job) || lifetime.IsCancellationRequested)
                throw new FormatException(I18n.Diagnostic("Unpacking cannot be repeated for this order.", "24d0685e37fc"));
            var (effective, options) = ArchiveOptionsForWork(state, job, retry: true);
            string[] inputs;
            ArchiveVolumeStamp[]? volumes;
            try
            {
                inputs = ArchiveInputs(job, ArchivePolicyFor(job), retry: true);
                if (inputs.Length == 0) throw new IOException(I18n.Diagnostic("The archive files for this order were not found.", "3fe50be1bf64"));
                volumes = expectedRevision is null ? null : ArchiveRetryVolumes(inputs);
            }
            catch (Exception error) when (expectedRevision is not null && error is IOException or UnauthorizedAccessException or FormatException)
            { throw new ArchiveRetryRevisionException(); }
            if (volumes is not null)
            {
                var description = new ArchiveTaskPlan(job.Id, true, inputs, options, options.VerifyExistingFiles, ArchiveRetryRoot(job, options));
                var revision = ArchiveRetryRevision(description, volumes);
                if (!revision.Equals(expectedRevision, StringComparison.OrdinalIgnoreCase)) throw new ArchiveRetryRevisionException(revision);
            }
            var previous = (job.Archive, job.ArchiveInputNames, job.ArchiveRunOptions, job.ArchiveHistory);
            var plan = PrepareArchiveWork(job, inputs, effective, options, retry: true, password, volumes, expectedRevision?.ToLowerInvariant());
            try { Storage.Save(state); }
            catch { (job.Archive, job.ArchiveInputNames, job.ArchiveRunOptions, job.ArchiveHistory) = previous; throw; }
            LaunchArchiveWork(plan);
        }
    }

    private ArchiveTaskPolicy ArchivePolicyFor(DownloadItem job) => ArchivePolicyFor(job, state);

    private static ArchiveTaskPolicy ArchivePolicyFor(DownloadItem job, State state) => new(job.AutoExtractZip ?? state.AutoExtractZip,
        job.AutoExtractAdditionalFormats ?? state.AutoExtractAdditionalArchiveFormats,
        job.AutoExtractSplitZip ?? state.AutoExtractSplitZip, job.ArchiveRunOptions is { } run ? run.Folder : job.ArchiveFolder ?? state.ArchiveOptions?.Folder,
        (job.ArchiveRunOptions ?? state.ArchiveOptions)?.ExtractNestedZip == true);

    private PlannedArchive? PrepareAutomaticArchive(DownloadItem job)
    {
        if (!ArchivePolicyFor(job).Enabled || lifetime.IsCancellationRequested) return null;
        try
        {
            var inputs = ArchiveInputs(job, ArchivePolicyFor(job), retry: false);
            if (inputs.Length == 0) return null;
            var (effective, options) = ArchiveOptionsForWork(state, job, retry: false);
            return PrepareArchiveWork(job, inputs, effective, options, retry: false);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            job.Archive = new("failed", Error: error.Message);
            TaskEvent(job, "archive-failed");
            return null;
        }
    }

    private static string[] ArchiveInputs(DownloadItem job, ArchiveTaskPolicy policy, bool retry)
    {
        if (job.Kind == "usenet" && !File.Exists(job.File))
        {
            if (!Directory.Exists(job.File)) return [];
            RejectReparsePoint(job.File);
            if (retry && job.ArchiveInputNames is { Length: > 0 } names)
                return ArchiveExtraction.UniqueArchiveRetryInputs(names.Select(name =>
                {
                    if (name != Path.GetFileName(name) || name is "" or "." or "..")
                        throw new IOException(I18n.Diagnostic("A stored archive name is invalid.", "1093bb35cd2a"));
                    var input = Path.Combine(job.File, name);
                    if (!File.Exists(input)) throw new IOException($"The archive is missing: {name}");
                    return input;
                }));
            var files = new DirectoryInfo(job.File).EnumerateFiles()
                .Where(file => !file.Attributes.HasFlag(FileAttributes.ReparsePoint)).Select(file => file.FullName);
            return ArchiveExtraction.AutomaticArchiveInputs(files, retry || policy.AdditionalFormats, retry || policy.SplitZip);
        }
        if (!File.Exists(job.File)) return [];
        if (retry && ArchiveExtraction.IsSupported(job.File))
            return ArchiveExtraction.UniqueArchiveRetryInputs([job.File]);
        return ArchiveExtraction.IsAutomaticArchive(job.File, policy.AdditionalFormats, policy.SplitZip)
            ? [job.File] : [];
    }

    private static (ArchiveExtractOptions Effective, ArchiveExtractOptions Run) ArchiveOptionsForWork(State snapshot, DownloadItem job, bool retry)
    {
        var settings = snapshot.ArchiveOptions ?? new();
        var effective = retry && job.ArchiveRunOptions is { } previousOptions ? previousOptions : settings with
        {
            Folder = job.ArchiveFolder ?? settings.Folder,
            SubfolderPattern = settings.Subfolder ? settings.SubfolderPattern.Replace("{date}",
                DateTime.Now.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal) :
                settings.SubfolderPattern,
            Excludes = settings.Excludes?.ToArray()
        };
        var options = effective with
        {
            OnConflict = retry || effective.OnConflict == ArchiveConflict.Replace ? ArchiveConflict.Stop : effective.OnConflict,
            VerifyExistingFiles = retry, Excludes = effective.Excludes?.ToArray()
        };
        return (effective, options);
    }

    private PlannedArchive PrepareArchiveWork(DownloadItem job, string[] inputs, ArchiveExtractOptions effective,
        ArchiveExtractOptions options, bool retry, string? password = null, ArchiveVolumeStamp[]? volumes = null, string? reviewedRevision = null)
    {
        job.ArchiveRunOptions = effective;
        var previous = job.Archive;
        string? previousId = previous is null ? null : previous.AttemptId ?? Guid.NewGuid().ToString("N");
        if (previous is not null)
            job.ArchiveHistory = [.. (job.ArchiveHistory ?? []).TakeLast(4), previous with { AttemptId = previousId }];
        job.Archive = new("waiting")
        {
            Progress = new(0, inputs.Length, 0, 0, null), OutputFolders = retry ? job.Archive?.OutputFolders : null,
            AttemptId = Guid.NewGuid().ToString("N"), QueuedAt = DateTimeOffset.UtcNow,
            PreviousAttemptId = retry ? previousId : null, ReviewedRevision = reviewedRevision,
            DownloadTransportRunId = (retry ? previous?.DownloadTransportRunId : null) ??
                job.DownloadTransportRuns?.LastOrDefault(run => run.Status is "finished" or "local-finished")?.Id,
            UsenetAttemptId = (retry ? previous?.UsenetAttemptId : null) ??
                job.UsenetAttempts?.LastOrDefault(run => run.Outcome == "finished")?.Id
        };
        if (job.Kind == "usenet" && Directory.Exists(job.File))
            job.ArchiveInputNames = inputs.Select(input => Path.GetFileName(input)).ToArray();
        string[] passwords = (job.JobArchivePasswords ?? []).Concat(state.UseSavedArchivePasswords ? state.ArchivePasswords : [])
            .Distinct(StringComparer.Ordinal).Take(30).ToArray();
        return new(job, inputs, options, passwords, password, volumes);
    }

    private void LaunchArchiveWork(PlannedArchive plan)
    {
        var stop = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        activeArchives.Add(plan.Job.Id,
            new(Task.Run(() => RunArchiveTask(plan, stop)), stop));
    }

    private async Task RunArchiveTask(PlannedArchive plan, CancellationTokenSource stop)
    {
        var (job, inputs, options, passwords, password, reviewedVolumes) = plan;
        ArchiveTaskStatus result;
        var queued = job.Archive!;
        DateTimeOffset? startedAt = null, checkpointedAt = null;
        string[] finishedFolders = queued.OutputFolders ?? [];
        var folders = new HashSet<string>(finishedFolders, StringComparer.OrdinalIgnoreCase);
        int files = 0, finished = 0, currentFiles = 0, verified = 0, skipped = 0;
        long written = 0, currentBytes = 0;
        int earlier = 0;
        Queue<ArchiveInputReceipt> receipts = [];
        string? archive = null;
        int? groupNumber = null;
        ArchiveVolumeStamp[]? currentStamps = null;
        var progress = new ExtractionProgress((count, bytes) =>
        {
            currentFiles = count;
            currentBytes = bytes;
            lock (gate) job.Archive = WithArchiveProgress(new("running"));
        });
        try
        {
            await archiveSlot.WaitAsync(stop.Token);
            try
            {
                stop.Token.ThrowIfCancellationRequested();
                var reviewedSets = reviewedVolumes is null ? null : inputs.ToDictionary(input => input, input => ReviewedArchiveStamps(input), StringComparer.OrdinalIgnoreCase);
                if (reviewedSets is not null && !reviewedVolumes!.SequenceEqual(inputs.SelectMany(input => reviewedSets[input])
                    .DistinctBy(volume => volume.Path, StringComparer.OrdinalIgnoreCase)))
                {
                    var priorStamps = reviewedVolumes!.ToDictionary(volume => volume.Path, StringComparer.OrdinalIgnoreCase);
                    var changed = inputs.FirstOrDefault(input => reviewedSets[input].Any(volume => priorStamps.GetValueOrDefault(volume.Path) != volume));
                    throw new ArchiveRetryRevisionException(archiveName: changed is null ? null : Path.GetFileName(changed));
                }
                lock (gate)
                {
                    startedAt = DateTimeOffset.UtcNow;
                    job.Archive = WithArchiveProgress(new("running"));
                    TaskEvent(job, "archive-started");
                }
                for (int index = 0; index < inputs.Length; index++)
                {
                    stop.Token.ThrowIfCancellationRequested();
                    var input = inputs[index];
                    archive = Path.GetFileName(input);
                    groupNumber = index + 1;
                    lock (gate) job.Archive = WithArchiveProgress(new("running"));
                    using var inputLease = new ArchiveReadLease();
                    var guardedStamps=ReviewedArchiveStamps(input,inputLease);
                    currentStamps = reviewedSets is null ? null : guardedStamps;
                    if (currentStamps is not null && !reviewedSets![input].SequenceEqual(currentStamps))
                        throw new ArchiveRetryRevisionException(archiveName: archive);
                    var sourceDigests=await inputLease.HashInputs(stop.Token).ConfigureAwait(false);
                    if (job.Kind == "usenet" || options.VerifyExistingFiles)
                        for (string? path = input; path is not null; path = Path.GetDirectoryName(path))
                            RejectReparsePoint(path);
                    var extracted = await ArchiveExtraction.Extract(input, options, stop.Token, progress, password, passwords);
                    folders.Add(extracted.Folder);
                    folders.UnionWith(extracted.NestedFolders ?? []);
                    finishedFolders = folders.Order(StringComparer.OrdinalIgnoreCase).ToArray();
                    files += extracted.Files + extracted.VerifiedExistingFiles;
                    verified += extracted.VerifiedExistingFiles;
                    skipped += extracted.Skipped;
                    written += extracted.Bytes;
                    AddReceipt(new(archive, "finished", extracted.Folder, extracted.Files, extracted.VerifiedExistingFiles,
                        extracted.Skipped, extracted.Bytes, DateTimeOffset.UtcNow){SourceDigests=sourceDigests});
                    finished++;
                    archive = null;
                    groupNumber = null;
                    currentStamps = null;
                    currentFiles = 0;
                    currentBytes = 0;
                    SaveCompletedArchiveGroup();
                }
                archive = null;
                result = new("finished", folders.Count == 1 ? folders.Single() : null, Files: files);
            }
            finally { archiveSlot.Release(); }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        { result = new("cancelled", Error: "Files that have already been unpacked will remain.", Files: files + currentFiles); }
        catch (ArchivePasswordException error)
        { result = new("password", Error: ArchiveError(error), Files: files + currentFiles) { FailureCode = "archive_password_needed" }; }
        catch (ArchiveRetryRevisionException error)
        {
            archive ??= error.ArchiveName;
            result = new("failed", Error: error.Message, Files: files + currentFiles) { FailureCode = "archive_retry_revision_changed" };
        }
        catch (Exception error)
        { result = new("failed", Error: ArchiveError(error), Files: files + currentFiles); }

        if (archive is not null && result.Status != "finished")
            AddReceipt(new(archive, result.Status, null, currentFiles, 0, 0, currentBytes, DateTimeOffset.UtcNow) { FailureCode = result.FailureCode });
        result = WithArchiveProgress(result) with { FinishedAt = DateTimeOffset.UtcNow };

        void SaveCompletedArchiveGroup()
        {
            lock (gate)
            {
                var recordedAt = DateTimeOffset.UtcNow;
                var snapshot = WithArchiveProgress(new("running", Files: files));
                job.Archive = snapshot with { CheckpointedAt = recordedAt };
                try
                {
                    Storage.Save(state);
                    checkpointedAt = recordedAt;
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    job.Archive = snapshot;
                }
            }
        }

        ArchiveTaskStatus WithArchiveProgress(ArchiveTaskStatus status) => status with
        {
            Progress = ArchiveProgress(), OutputFolders = finishedFolders, InputReceipts = receipts.ToArray(), EarlierInputReceipts = earlier,
            AttemptId = queued.AttemptId, QueuedAt = queued.QueuedAt, StartedAt = startedAt,
            PreviousAttemptId = queued.PreviousAttemptId, CheckpointedAt = checkpointedAt,
            DownloadTransportRunId = queued.DownloadTransportRunId, UsenetAttemptId = queued.UsenetAttemptId, ReviewedRevision = queued.ReviewedRevision
        };

        void AddReceipt(ArchiveInputReceipt receipt)
        {
            if (receipts.Count == 32) { receipts.Dequeue(); earlier++; }
            receipts.Enqueue(receipt with
            {
                GroupNumber = groupNumber, ReviewedVolumes = currentStamps?.Length, ReviewedVolumeBytes = currentStamps?.Sum(volume => volume.Bytes)
            });
        }

        ArchiveTaskProgress ArchiveProgress() => new(finished, inputs.Length, files + currentFiles, written + currentBytes, archive)
        { VerifiedExistingFiles = verified, SkippedFiles = skipped };

        string ArchiveError(Exception error) => inputs.Length > 1 && archive is not null ? $"{archive} · {error.Message}" : error.Message;

        lock (gate)
        {
            job.Archive = result;
            if (result.Status == "finished") job.ArchiveInputNames = null;
            TaskEvent(job, "archive-" + result.Status);
            try { Storage.Save(state); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            { job.Archive = result with { Error = (result.Error is string detail ? detail + " " : "") + "The status could not be saved." }; }
            finally { activeArchives.Remove(job.Id); stop.Dispose(); }
            if (result.Status == "finished" && job.ContentProof is null) ScheduleContentIndex(job);
        }
    }
}
