namespace MultiTunnelDL.Core;

public sealed record Ed2kQueuedUpload(string Id, string File, string Digest, long Size, int Position,
    string Phase, DateTimeOffset RequestedAt, DateTimeOffset? GrantedAt, DateTimeOffset? QueueDeadline = null, long BytesSent = 0);

internal sealed class Ed2kUploadQueue(TimeProvider? timeProvider = null)
{
    private readonly object gate = new();
    private readonly TimeProvider clock = timeProvider ?? TimeProvider.System;
    private readonly LinkedList<Entry> waiting = [];
    private readonly Dictionary<Ed2kShare, Ed2kPartProof> checkedParts = [];
    private Entry? active;
    private TaskCompletionSource changed = new(TaskCreationOptions.RunContinuationsAsynchronously);

    internal sealed class Entry(Ed2kUploadQueue owner, Ed2kShare share, DateTimeOffset requestedAt, string? peerKey) : IDisposable
    {
        internal string Id { get; } = Guid.NewGuid().ToString("N");
        internal Ed2kShare Share { get; } = share;
        internal string? PeerKey { get; } = peerKey;
        internal DateTimeOffset RequestedAt { get; } = requestedAt;
        internal DateTimeOffset? GrantedAt { get; set; }
        internal DateTimeOffset Deadline => RequestedAt.AddMinutes(3);
        internal long BytesSent { get; set; }
        internal bool Sending { get; set; }
        internal TaskCompletionSource Granted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource<string> Revoked { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal LinkedListNode<Entry>? Node { get; set; }
        internal (uint Rank, Task Changed) WaitState => owner.WaitState(this);
        internal void BeginSending() => owner.BeginSending(this);
        internal void ReportSent(int bytes) => owner.ReportSent(this, bytes);
        public void Dispose() => owner.Release(this);
    }

    internal Entry? Enqueue(Ed2kShare share) => Enqueue(share, null).Entry;

    internal (Entry? Entry, string? Rejection) Enqueue(Ed2kShare share, string? peerKey)
    {
        lock (gate)
        {
            var now = clock.GetUtcNow();
            ExpireWaiting(now);
            if (peerKey is not null && (active?.PeerKey == peerKey || waiting.Any(candidate => candidate.PeerKey == peerKey)))
                return (null, "queue-duplicate");
            if (waiting.Count >= 7) return (null, "queue-full");
            var entry = new Entry(this, share, now, peerKey);
            if (active is null) Grant(entry);
            else entry.Node = waiting.AddLast(entry);
            return (entry, null);
        }
    }

    internal bool CancelWaiting(string id)
    {
        lock (gate)
        {
            var entry = waiting.FirstOrDefault(candidate => candidate.Id == id);
            if (entry?.Node is not { } node) return false;
            Revoke(node, "queue-cancelled");
            Changed();
            return true;
        }
    }

    internal void RememberParts(Ed2kShare share, Ed2kPartProof proof)
    {
        lock (gate)
        {
            if (checkedParts.Count >= Ed2kShareFiles.Maximum && !checkedParts.ContainsKey(share)) return;
            checkedParts[share] = proof;
        }
    }

    internal Ed2kPartProof? VerifiedParts(Ed2kShare share)
    {
        lock (gate) return checkedParts.GetValueOrDefault(share);
    }

    internal void RevokeUnshared(IReadOnlySet<Ed2kShare> exports)
    {
        lock (gate)
        {
            foreach (var proof in checkedParts.Keys.Where(share => !exports.Contains(share)).ToArray()) checkedParts.Remove(proof);
            var missing = waiting.Where(entry => !exports.Contains(entry.Share)).ToArray();
            foreach (var entry in missing) Revoke(entry.Node!, "revoked");
            bool activeRevoked = active is { } current && !exports.Contains(current.Share) && current.Revoked.TrySetResult("revoked");
            if (activeRevoked || missing.Length > 0) Changed();
        }
    }

    private void Revoke(LinkedListNode<Entry> node, string reason)
    {
        waiting.Remove(node);
        node.Value.Node = null;
        node.Value.Revoked.TrySetResult(reason);
    }

    private void ExpireWaiting(DateTimeOffset now)
    {
        var expired = waiting.Where(entry => entry.Deadline <= now).ToArray();
        foreach (var entry in expired) Revoke(entry.Node!, "queue-timeout");
        if (expired.Length > 0) Changed();
    }

    private void Changed()
    {
        var prior = changed;
        changed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        prior.TrySetResult();
    }

    internal Ed2kQueuedUpload[] Snapshot()
    {
        lock (gate)
        {
            ExpireWaiting(clock.GetUtcNow());
            var queue = waiting.Select((entry, index) => Describe(entry, index + 1, "waiting"));
            if (active is not { } current) return [.. queue];
            string phase = current.Revoked.Task.IsCompleted ? "revoking" : current.Sending ? "sending" : "verifying";
            return [Describe(current, 0, phase), .. queue];
        }

        static Ed2kQueuedUpload Describe(Entry entry, int position, string phase) => new(entry.Id, entry.Share.Name,
            entry.Share.Digest, entry.Share.Size, position, phase, entry.RequestedAt, entry.GrantedAt,
            position > 0 ? entry.Deadline : null, entry.BytesSent);
    }

    private void BeginSending(Entry entry)
    {
        lock (gate)
            if (active == entry) entry.Sending = true;
    }

    private void ReportSent(Entry entry, int bytes)
    {
        lock (gate)
            if (active == entry) entry.BytesSent += bytes;
    }

    private (uint Rank, Task Changed) WaitState(Entry entry)
    {
        lock (gate)
        {
            ExpireWaiting(clock.GetUtcNow());
            uint rank = 1;
            for (var node = waiting.First; node is not null; node = node.Next, rank++)
                if (node.Value == entry) return (rank, changed.Task);
            return (0, changed.Task);
        }
    }

    private void Grant(Entry entry)
    {
        entry.Node = null;
        active = entry;
        entry.GrantedAt = clock.GetUtcNow();
        entry.Granted.TrySetResult();
    }

    private void Release(Entry entry)
    {
        lock (gate)
        {
            if (entry.Node is { } node)
            {
                waiting.Remove(node);
                entry.Node = null;
                Changed();
            }
            else if (active == entry)
            {
                active = null;
                ExpireWaiting(clock.GetUtcNow());
                if (waiting.First is { } next)
                {
                    waiting.RemoveFirst();
                    Grant(next.Value);
                }
                Changed();
            }
        }
    }
}
