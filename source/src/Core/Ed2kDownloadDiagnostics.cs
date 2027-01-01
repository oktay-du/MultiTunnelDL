namespace MultiTunnelDL.Core;

public sealed record Ed2kDownloadSource(string Kind, string Endpoint, string Status, int VerifiedParts, long VerifiedBytes);
public sealed record Ed2kDownloadPart(int Index, long Offset, int Bytes, string Kind, string? Endpoint, string Verification);
public sealed record Ed2kVerificationSource(string Kind, int Parts, long Bytes);
public sealed record Ed2kVerifiedRange(int FirstPart, int PartCount, long Offset, long Bytes,
    string Kind, string? Endpoint, string Verification);
public sealed record Ed2kSourceAttempt(string Kind, string Endpoint, long RequestedOffset, long RetainedThrough,
    long DiscardedWrittenBytes, long IgnoredMirrorPrefixBytes, string Outcome);
public sealed record Ed2kResumeCheck(long FoundBytes, long VerifiedBytes, long DiscardedBytes, string Outcome);
public sealed record Ed2kVerificationRun(DateTimeOffset StartedAt, DateTimeOffset FinishedAt, string Outcome, string RouteId,
    string Route, long FileSize, bool FileHashVerified, Ed2kVerificationSource[] Sources)
{
    public string? RunId { get; init; }
    public Ed2kDownloadSource[] Endpoints { get; init; } = [];
    public int EndpointCount { get; init; }
    public Ed2kVerifiedRange[]? PartRanges { get; init; }
    public int? PartRangeCount { get; init; }
    public string? HashsetOrigin { get; init; }
    public Ed2kResumeCheck? ResumeCheck { get; init; }
    public Ed2kSourceAttempt[] Attempts { get; init; } = [];
}
public sealed record Ed2kDownloadDiagnostics(long? FileSize, string? Route, bool Running, bool FileHashVerified,
    Ed2kDownloadSource[] Sources, Ed2kDownloadPart[] Parts)
{
    public Ed2kVerificationRun[] Runs { get; init; } = [];
    public int VerifiedParts { get; init; }
    public long VerifiedBytes { get; init; }
    public string? HashsetOrigin { get; init; }
    public Ed2kResumeCheck? ResumeCheck { get; init; }
    public Ed2kSourceAttempt[] Attempts { get; init; } = [];
}

internal sealed class Ed2kTransferObservations
{
    internal sealed record Source(string Kind, string Endpoint);

    private readonly object gate = new();
    private readonly Dictionary<Source, string> sources = [];
    private readonly List<(Source? Source, Ed2kDownloadPart Part)> verified = [];
    private readonly Queue<Ed2kSourceAttempt> attempts = [];
    private long? fileSize;
    private bool finalHash;
    private string? hashsetOrigin;
    private Ed2kResumeCheck? resumeCheck;

    internal void Initialize(long size, string? origin = null)
    {
        lock (gate)
        {
            fileSize = size;
            verified.Clear();
            sources.Clear();
            attempts.Clear();
            finalHash = false;
            hashsetOrigin = origin;
            resumeCheck = null;
        }
    }

    internal void LearnedHashset() { lock (gate) hashsetOrigin = "peer"; }
    internal void ReportResume(Ed2kResumeCheck value) { lock (gate) resumeCheck = value; }

    internal void Register(Source source) { lock (gate) sources.TryAdd(source, "Available"); }

    internal void Report(Source source, string status) { lock (gate) sources[source] = status; }

    internal void RecordAttempt(Ed2kSourceAttempt attempt)
    {
        lock (gate)
        {
            if (attempts.Count == 32) attempts.Dequeue();
            attempts.Enqueue(attempt);
        }
    }

    internal void RetainPrefix(long offset)
    {
        lock (gate) verified.RemoveAll(entry => entry.Part.Offset + entry.Part.Bytes > offset);
    }

    internal void VerifiedThrough(long offset, Source? source, string verification)
    {
        lock (gate)
        {
            long end = verified.Count == 0 ? 0 : verified[^1].Part.Offset + verified[^1].Part.Bytes;
            for (; end < offset; end += Ed2kFile.PartSize)
            {
                var part = new Ed2kDownloadPart((int)(end / Ed2kFile.PartSize), end,
                    (int)Math.Min(Ed2kFile.PartSize, offset - end), source?.Kind ?? "Local", source?.Endpoint, verification);
                verified.Add((source, part));
            }
        }
    }

    internal void VerifyFile() { lock (gate) finalHash = true; }

    internal Ed2kDownloadDiagnostics Snapshot(string? route, bool running)
    {
        lock (gate)
        {
            var totals = verified.Where(entry => entry.Source is not null).GroupBy(entry => entry.Source!)
                .ToDictionary(group => group.Key, group => (Count: group.Count(), Bytes: group.Sum(entry => (long)entry.Part.Bytes)));
            return new(fileSize, route, running, finalHash, sources.Select(entry =>
            {
                var (count, bytes) = totals.GetValueOrDefault(entry.Key);
                return new Ed2kDownloadSource(entry.Key.Kind, entry.Key.Endpoint, entry.Value, count, bytes);
            }).ToArray(), verified.Select(entry => entry.Part).ToArray())
            {
                VerifiedParts = verified.Count, VerifiedBytes = verified.Sum(entry => (long)entry.Part.Bytes),
                HashsetOrigin = hashsetOrigin, ResumeCheck = resumeCheck, Attempts = attempts.ToArray()
            };
        }
    }
}
