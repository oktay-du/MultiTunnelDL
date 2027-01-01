namespace MultiTunnelDL.Core;

internal static partial class Torrent
{
    internal sealed record PieceAttempt(int Index, bool Primary, string Endpoint, Uri? Mirror, bool Extra,
        int Received, string Outcome, TimeSpan Duration);

    // One instance per selected layout and SaveParallel run. Only the writer may expose a verified piece.
    internal sealed class PieceReservations(SortedSet<int> pending, object sync, CancellationTokenSource stop,
        Action<PieceAttempt>? report)
    {
        private sealed class Flight
        {
            internal readonly List<Lease> Active = [];
            internal bool Competing;
            internal Lease? Writer;
        }

        internal sealed class Lease(int index, bool primary, string endpoint, Uri? mirror, bool extra,
            CancellationToken token) : IDisposable
        {
            internal readonly int Index = index;
            internal readonly bool Primary = primary;
            internal readonly string Endpoint = endpoint;
            internal readonly Uri? Mirror = mirror;
            internal readonly bool Extra = extra;
            internal readonly long Started = Environment.TickCount64;
            internal long LastActivity = Environment.TickCount64;
            internal readonly CancellationTokenSource Source = CancellationTokenSource.CreateLinkedTokenSource(token);
            internal int Received;
            internal volatile bool Superseded;
            internal string Outcome = "incomplete";
            internal void Progress(int bytes)
            {
                Received += bytes;
                Volatile.Write(ref LastActivity, Environment.TickCount64);
            }

            public void Dispose() => Source.Dispose();
        }

        private readonly Dictionary<int, Flight> active = [];
        private TaskCompletionSource changed = new(TaskCreationOptions.RunContinuationsAsynchronously);

        private void Signal()
        {
            changed.TrySetResult();
            changed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        internal async Task<Lease?> Take(Func<int, bool> covers, bool primary, string endpoint, Uri? mirror)
        {
            while (!stop.IsCancellationRequested)
            {
                Task signal;
                int delay = Timeout.Infinite;
                lock (sync)
                {
                    // Reserve a disjoint range first. Do not race two requests to the same endpoint.
                    int index = (mirror is null ? pending.AsEnumerable() : pending.Reverse()).FirstOrDefault(covers, -1);
                    if (index >= 0)
                    {
                        pending.Remove(index);
                        var first = new Lease(index, primary, endpoint, mirror, false, stop.Token);
                        var flight = new Flight();
                        flight.Active.Add(first);
                        active.Add(index, flight);
                        Signal();
                        return first;
                    }
                    bool possible = false;
                    foreach (var (piece, flight) in active)
                    {
                        if (!covers(piece)) continue;
                        possible = true;
                        if (flight.Competing || flight.Writer != null) continue;
                        var first = flight.Active[0];
                        if (first.Endpoint == endpoint) continue;
                        // A live stream refreshes the lease on every data block. A stalled owner
                        // retains the right to finish until the second reply passes verification.
                        long remaining = (pending.Count == 0 ? 1500 : 3500) -
                            (Environment.TickCount64 - Volatile.Read(ref first.LastActivity));
                        if (remaining > 0)
                        {
                            delay = delay < 0 ? (int)remaining : Math.Min(delay, (int)remaining);
                            continue;
                        }
                        var other = new Lease(piece, primary, endpoint, mirror, true, stop.Token);
                        flight.Competing = true;
                        flight.Active.Add(other);
                        return other;
                    }
                    if (!possible) return null;
                    signal = changed.Task;
                }
                try { await signal.WaitAsync(TimeSpan.FromMilliseconds(delay), stop.Token); }
                catch (TimeoutException) { /* Re-evaluate against current progress. */ }
            }
            return null;
        }

        // Called after hashing, before taking the output lock. Disk failures abort this run,
        // and a later resume always re-checks the bytes on disk.
        internal async Task<bool> Commit(Lease lease, Func<Task> write, Action publish)
        {
            lock (sync)
            {
                if (!active.TryGetValue(lease.Index, out var flight) || flight.Writer != null ||
                    !flight.Active.Contains(lease))
                {
                    lease.Outcome = "duplicate";
                    return false;
                }
                stop.Token.ThrowIfCancellationRequested();
                flight.Writer = lease;
            }

            try { await write(); }
            catch { await stop.CancelAsync(); throw; }

            Lease? other;
            bool done;
            lock (sync)
            {
                var flight = active[lease.Index];
                lease.Outcome = "stored";
                publish();
                other = flight.Active.FirstOrDefault(a => a != lease);
                if (other != null) other.Superseded = true;
                active.Remove(lease.Index);
                done = pending.Count == 0 && active.Count == 0;
                Signal();
            }
            if (other != null)
            {
                try { await other.Source.CancelAsync(); }
                catch (ObjectDisposedException) { /* The other response already returned. */ }
            }
            if (done) await stop.CancelAsync();
            return true;
        }

        internal void Release(Lease lease)
        {
            lock (sync)
            {
                if (active.TryGetValue(lease.Index, out var flight) && flight.Active.Remove(lease))
                {
                    if (flight.Active.Count == 0)
                    {
                        active.Remove(lease.Index);
                        pending.Add(lease.Index);
                    }
                    Signal();
                }
            }
            if (lease.Superseded && lease.Outcome == "incomplete") lease.Outcome = "superseded";
            report?.Invoke(new(lease.Index, lease.Primary, lease.Endpoint, lease.Mirror, lease.Extra,
                lease.Received, lease.Outcome, TimeSpan.FromMilliseconds(Environment.TickCount64 - lease.Started)));
        }
    }
}
