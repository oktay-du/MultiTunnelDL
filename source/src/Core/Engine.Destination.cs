namespace MultiTunnelDL.Core;

public sealed partial class Engine
{
    private sealed class DestinationConflictException(string name, bool skip) : IOException
    {
        public string OutputName { get; } = name;
        public bool Skip { get; } = skip;
    }

    private static void ValidateDestinationPolicy(string? policy)
    {
        if (policy is not (null or "rename" or "ask" or "skip"))
            throw new FormatException(I18n.Diagnostic("In case of conflicts of objectives, renaming, enquiries and skipping are possible.", "5b406017a537"));
    }

    internal static string FinishDownload(string staging, string folder, string name, string policy, Action<string>? beforeMove = null)
    {
        if (policy == "rename" || policy is not ("ask" or "skip")) return Finish(staging, folder, name, beforeMove);
        var target = Path.Combine(folder, name);
        beforeMove?.Invoke(target);
        try
        {
            MoveOutput(staging, target);
            return target;
        }
        catch (IOException) when (File.Exists(target) || Directory.Exists(target))
        {
            throw new DestinationConflictException(name, policy == "skip");
        }
    }

    private readonly HashSet<string> resolvingDestinations = new(StringComparer.Ordinal);

    public async Task<DownloadTaskDetails> ResolveDestinationConflict(string id, string action, CancellationToken token = default)
    {
        if (action is not ("rename" or "skip" or "replace")) throw new FormatException(I18n.Diagnostic("Unknown conflict action.", "a68a5532b19f"));
        DownloadItem job;
        string staging, name;
        lock (gate)
        {
            job = state.Jobs.Find(item => item.Id == id) ?? throw new FormatException(I18n.Diagnostic("Unknown download ID.", "0299654def61"));
            if (job.Status != "Conflict" || job.PendingOutputName is not string pendingName || !Path.IsPathFullyQualified(job.File) ||
                pendingName != SanitizeFileName(pendingName) || Path.GetFileName(job.File) != $".dna-{id}.part")
                throw new FormatException(I18n.Diagnostic("For this order, no finished file awaits a conflict decision.", "bd1cd1c23e23"));
            staging = Path.GetFullPath(job.File);
            name = pendingName;
            if (!resolvingDestinations.Add(id)) throw new IOException(I18n.Diagnostic("The conflict of objectives is already being dealt with.", "4f2ce55ba7a6"));
        }
        try
        {
            var checkedAt = DateTimeOffset.UtcNow;
            var prepared = job.Kind == "usenet" && action == "rename"
                ? await Usenet.VerifyCompletedOutput(staging, token).ConfigureAwait(false) : null;
            return CommitDestinationConflict(job, staging, name, action, prepared, checkedAt, token);
        }
        finally { lock (gate) resolvingDestinations.Remove(id); }
    }

    private DownloadTaskDetails CommitDestinationConflict(DownloadItem job, string staging, string name, string action,
        Usenet.VerifiedOutput? prepared, DateTimeOffset checkedAt, CancellationToken token)
    {
        lock (gate)
        {
            token.ThrowIfCancellationRequested();
            var id = job.Id;
            if (!state.Jobs.Any(item => ReferenceEquals(item, job)) || job.Status != "Conflict" ||
                job.PendingOutputName != name || !string.Equals(Path.GetFullPath(job.File), staging, StringComparison.OrdinalIgnoreCase))
                throw new IOException(I18n.Diagnostic("The conflict of objectives has changed since the examination.", "220b3e333e45"));
            var folder = Path.GetDirectoryName(staging)!;
            var target = Path.Combine(folder, name);
            for (DirectoryInfo? directory = new(folder); directory is not null; directory = directory.Parent)
                RejectReparsePoint(directory.FullName);
            string? published = prepared?.PublishedPath;
            var sourceAttributes = RejectReparsePoint(published ?? staging);
            if (published is not null && (!sourceAttributes.HasFlag(FileAttributes.Directory) || Directory.Exists(staging)))
                throw Usenet.InvalidCompletedOutput();
            var sequence = state.TaskEventSequence;
            var events = state.TaskEvents.ToArray();
            var previous = job with { };
            var previousOwners = action == "replace" ? state.Jobs.Where(item => item.Id != id &&
                string.Equals(item.File, target, StringComparison.OrdinalIgnoreCase)).ToArray() : [];
            if (previousOwners.Any(item => item.Status is "Downloading" or "Conflict" || activeArchives.ContainsKey(item.Id)))
                throw new IOException(I18n.Diagnostic("Another job works with this file.", "8b7af423cbf1"));
            var ownerOutputs = previousOwners.Select(item => (item.File, item.OwnedOutput)).ToArray();
            string? final = null, backup = null;
            PlannedArchive? archivePlan = null;
            try
            {
                if (action == "rename")
                    final = published ?? Finish(staging, folder, name, job.Kind == "usenet" ? Usenet.PlanPublication(staging) : null);
                else if (action == "skip")
                {
                    final = Path.Combine(folder, $".dna-discard-{Guid.NewGuid():N}.part");
                    MoveOutput(staging, final);
                }
                else
                {
                    if (sourceAttributes.HasFlag(FileAttributes.Directory) || Directory.Exists(target))
                        throw new IOException(I18n.Diagnostic("Folders can be renamed or skipped in the event of a conflict.", "49097c75f11a"));
                    if (File.Exists(target))
                    {
                        RejectReparsePoint(target);
                        var swap = Path.Combine(folder, $".dna-backup-{Guid.NewGuid():N}.part");
                        File.Move(target, swap);
                        backup = swap;
                    }
                    File.Move(staging, target);
                    final = target;
                    foreach (var owner in previousOwners)
                    {
                        owner.File = "";
                        owner.OwnedOutput = false;
                    }
                }

                bool skip = action == "skip";
                job.Status = skip ? "Skipped" : "Finished";
                if (prepared is not null)
                {
                    (job.Bytes, job.Total) = (prepared.Bytes, prepared.Bytes);
                    BeginUsenetAttempt(state, job, "usenet-local", checkedAt);
                    job.UsenetPhase = "nzb-finalizing";
                    EndUsenetAttempt(job, "finished", DateTimeOffset.UtcNow);
                }
                job.File = skip ? "" : final;
                job.CompletedAt = DateTimeOffset.UtcNow;
                job.OwnedOutput = !skip;
                job.PendingOutputName = null;
                job.ResumeTag = null;
                job.Error = "";
                RecordDecision(job, skip ? "skipped" : "finished", skip ? "Conflict of objectives was skipped." :
                    "The file was stored after the conflict decision.", job.LastRouteId);
                TaskEvent(job, skip ? "skipped" : "finished");
                if (!skip) archivePlan = PrepareAutomaticArchive(job);
                if (job.Plugin is not null && !skip) SaveAfterPluginJobChange();
                else Storage.Save(state);
            }
            catch
            {
                state.Jobs[state.Jobs.IndexOf(job)] = previous;
                for (int index = 0; index < previousOwners.Length; index++)
                {
                    (previousOwners[index].File, previousOwners[index].OwnedOutput) = ownerOutputs[index];
                }
                state.TaskEvents = [.. events];
                state.TaskEventSequence = sequence;
                if (final is not null && published is null && !File.Exists(staging) && !Directory.Exists(staging))
                    MoveOutput(final, staging);
                if (backup is not null) File.Move(backup, target);
                throw;
            }
            if (backup is not null) DeletePartial(backup);
            if (job.Kind == "usenet") Usenet.ClearCompletion(staging);
            if (action == "skip") DeletePartial(final!);
            else if (archivePlan is not null) LaunchArchiveWork(archivePlan);
            else ScheduleContentIndex(job);
            return TaskDetails(id);
        }
    }

    private static void MoveOutput(string staging, string target)
    {
        if (Directory.Exists(staging)) Directory.Move(staging, target);
        else File.Move(staging, target);
    }
}
