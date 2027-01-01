namespace MultiTunnelDL.Core;

public sealed partial class Engine
{
    private readonly Dictionary<string, (DateTimeOffset FinishedAt, Ed2kDownloadDiagnostics Status)> ed2kDiagnostics = [];

    public Ed2kDownloadDiagnostics Ed2kDiagnosticStatus(string id)
    {
        lock (gate)
        {
            var job = FindEd2kDiagnosticTask(state, id);
            var history = CopyEd2kVerificationRuns(job);
            if (running.TryGetValue(job.Id, out var transfer))
            {
                var route = TorrentRouteName(transfer.ProfileId);
                var active = transfer.Ed2kObservations?.Snapshot(route, true) ?? new(null, route, true, false, [], []);
                return active with { Runs = history };
            }
            if (ed2kDiagnostics.TryGetValue(job.Id, out var previous))
                return previous.Status with { Parts = [.. previous.Status.Parts], Sources = [.. previous.Status.Sources], Attempts = [.. previous.Status.Attempts], Runs = history };
            return SavedEd2kDiagnostics(history);
        }
    }

    internal static Ed2kDownloadDiagnostics SavedEd2kDiagnosticStatus(string id) =>
        SavedEd2kDiagnostics(CopyEd2kVerificationRuns(FindEd2kDiagnosticTask(Storage.Read(), id)));

    public Ed2kVerificationRun Ed2kVerificationReceipt(string taskId, string runId)
    {
        lock (gate) return FindEd2kVerificationReceipt(state, taskId, runId);
    }

    internal static Ed2kVerificationRun SavedEd2kVerificationReceipt(string taskId, string runId) =>
        FindEd2kVerificationReceipt(Storage.Read(), taskId, runId);

    private static Ed2kVerificationRun FindEd2kVerificationReceipt(State saved, string taskId, string runId)
    {
        if (!Guid.TryParseExact(runId, "N", out var key)) throw new FormatException(I18n.Diagnostic("Indicate the eD2k test run identifier.", "27c77c2539ed"));
        string id = key.ToString("N");
        var job = FindEd2kDiagnosticTask(saved, taskId);
        var receipt = job.Ed2kVerificationRuns?.FirstOrDefault(run => run.RunId == id)
            ?? throw new FileNotFoundException(I18n.Diagnostic("The eD2k test run is not stored for this job.", "c30ea99e5bbc"));
        return CopyEd2kVerificationRun(receipt);
    }

    private static DownloadItem FindEd2kDiagnosticTask(State snapshot, string id) =>
        snapshot.Jobs.FirstOrDefault(job => job.Id == id && job.Kind == "ed2k") ??
            throw new FormatException(I18n.Diagnostic("The eD2k order was not found.", "4628716776b1"));

    private static Ed2kVerificationRun[] CopyEd2kVerificationRuns(DownloadItem job) =>
        (job.Ed2kVerificationRuns ?? []).TakeLast(4).Select(CopyEd2kVerificationRun).ToArray();

    private static Ed2kVerificationRun CopyEd2kVerificationRun(Ed2kVerificationRun run) =>
        run with { Sources = [.. run.Sources], Attempts = [.. run.Attempts], Endpoints = [.. run.Endpoints],
            PartRanges = run.PartRanges?.ToArray() };

    private static Ed2kDownloadDiagnostics SavedEd2kDiagnostics(Ed2kVerificationRun[] history)
    {
        var last = history.LastOrDefault();
        return new(last?.FileSize, last?.Route, false, last?.FileHashVerified == true, last?.Endpoints.ToArray() ?? [], [])
        {
            Runs = history, VerifiedParts = last?.Sources.Sum(item => item.Parts) ?? 0, VerifiedBytes = last?.Sources.Sum(item => item.Bytes) ?? 0,
            HashsetOrigin = last?.HashsetOrigin, ResumeCheck = last?.ResumeCheck, Attempts = last?.Attempts.ToArray() ?? []
        };
    }

    private void RetainEd2kDiagnostics(DownloadItem job, Transfer transfer)
    {
        if (transfer.Ed2kObservations is not { } observations) return;
        if (!ed2kDiagnostics.ContainsKey(job.Id) && ed2kDiagnostics.Count >= 32)
            ed2kDiagnostics.Remove(ed2kDiagnostics.MinBy(entry => entry.Value.FinishedAt).Key);
        var ended = DateTimeOffset.UtcNow;
        var route = TorrentRouteName(transfer.ProfileId);
        var snapshot = observations.Snapshot(route, false);
        ed2kDiagnostics[job.Id] = (ended, snapshot);
        if (snapshot.FileSize is not long size) return;
        var counts = snapshot.Parts.GroupBy(part => part.Kind, StringComparer.Ordinal)
            .Select(group => new Ed2kVerificationSource(group.Key, group.Count(), group.Sum(part => (long)part.Bytes)))
            .OrderByDescending(group => group.Bytes).ToArray();
        var (ranges, rangeCount) = ComposeEd2kPartRanges(snapshot.Parts);
        job.Ed2kVerificationRuns = [.. (job.Ed2kVerificationRuns ?? []).TakeLast(3),
            new(transfer.StartedAt, ended, TaskStatus(job), transfer.ProfileId, route, size, snapshot.FileHashVerified, counts)
            {
                RunId = transfer.TransportRunId, HashsetOrigin = snapshot.HashsetOrigin, ResumeCheck = snapshot.ResumeCheck,
                Attempts = snapshot.Attempts, EndpointCount = snapshot.Sources.Length,
                PartRanges = ranges, PartRangeCount = rangeCount,
                Endpoints = snapshot.Sources.OrderByDescending(source => source.VerifiedBytes).Take(32).ToArray()
            }];
    }
    internal static (Ed2kVerifiedRange[] Retained, int Total) ComposeEd2kPartRanges(IEnumerable<Ed2kDownloadPart> parts)
    {
        const int retainedRanges = 256;
        var ranges = new Queue<Ed2kVerifiedRange>();
        Ed2kVerifiedRange? current = null;
        int total = 0;
        foreach (var part in parts)
        {
            if (current is { } previous && previous.FirstPart + previous.PartCount == part.Index &&
                previous.Offset + previous.Bytes == part.Offset && previous.Kind == part.Kind &&
                previous.Endpoint == part.Endpoint && previous.Verification == part.Verification)
            {
                current = previous with { PartCount = previous.PartCount + 1, Bytes = previous.Bytes + part.Bytes };
                continue;
            }
            if (current is not null) Keep(current);
            current = new(part.Index, 1, part.Offset, part.Bytes, part.Kind, part.Endpoint, part.Verification);
        }
        if (current is not null) Keep(current);
        return (ranges.ToArray(), total);

        void Keep(Ed2kVerifiedRange range)
        {
            if (ranges.Count == retainedRanges) ranges.Dequeue();
            ranges.Enqueue(range);
            total++;
        }
    }
}
