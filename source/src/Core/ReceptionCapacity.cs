namespace MultiTunnelDL.Core;

// One physical tuner or explicitly configured provider group shares local
// reception slots. Only playback can be preempted.
internal static class ReceptionCapacity
{
    private sealed class Pool
    {
        internal readonly List<Lease> Active=[];
        internal Lease? Pending;
    }
    private static readonly Dictionary<string,Pool> Pools=new(StringComparer.Ordinal);
    internal static bool RecordingsFull(TvReceptionCapacity limit)
    {
        lock(Pools)
        {
            if(!Pools.TryGetValue(limit.Key,out var pool))return false;
            return pool.Active.Count(item=>item.Recording)+(pool.Pending==null?0:1)>=EffectiveLimit(pool,limit.Limit);
        }
    }
    private static int EffectiveLimit(Pool pool,int requested)=>pool.Active.Count==0?requested:
        Math.Min(requested,pool.Active.Min(item=>item.Capacity));
    internal static async Task<Lease> Acquire(TvReceptionCapacity limit,bool recording,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if(limit.Limit is <1 or >32)throw new FormatException(I18n.Diagnostic("Receiving capacity invalid.", "ffec1d05c828"));
        Pool pool;
        Lease playback;
        lock(Pools)
        {
            if(!Pools.TryGetValue(limit.Key,out var existing)){pool=new();Pools.Add(limit.Key,pool);}
            else pool=existing;
            if(pool.Pending!=null)throw new IOException(limit.Name+(" " + I18n.Diagnostic("is reserved for a recording.", "4434234fbacf")));
            if(pool.Active.Count<EffectiveLimit(pool,limit.Limit))
            {
                var free=new Lease(limit,recording,token);
                pool.Active.Add(free);
                return free;
            }
            playback=recording?pool.Active.FirstOrDefault(item=>!item.Recording)!:null!;
            if(playback==null || pool.Active.Count>EffectiveLimit(pool,limit.Limit))
                throw new IOException(limit.Name+(" " + I18n.Diagnostic("has no free reception.", "17344094b149")));
            pool.Pending=playback;
        }
        try
        {
            playback.Preempt();
            try{await playback.Released.Task.WaitAsync(TimeSpan.FromSeconds(8),token).ConfigureAwait(false);}
            catch(TimeoutException){throw new IOException(I18n.Diagnostic("The current playback could not be finished yet.", "e27132eaf908"));}
            token.ThrowIfCancellationRequested();
            lock(Pools)
            {
                if(pool.Active.Count>=EffectiveLimit(pool,limit.Limit))
                    throw new IOException(limit.Name+(" " + I18n.Diagnostic("is still underway.", "385822052699")));
                var lease=new Lease(limit,true,token);
                pool.Active.Add(lease);
                return lease;
            }
        }
        finally
        {
            lock(Pools)
            {
                pool.Pending=null;
                if(pool.Active.Count==0)Pools.Remove(limit.Key);
            }
        }
    }
    internal static async Task<Lease?> AcquireProvider(string source,bool recording,CancellationToken token)
    {
        var capacity=TvLibrary.ProviderCapacity(source);
        return capacity==null?null:await Acquire(capacity,recording,token).ConfigureAwait(false);
    }

    internal sealed class Lease:IDisposable
    {
        private readonly string key;
        private readonly CancellationTokenSource cancellation;
        private readonly object cancellationGate=new();
        private Task? stopping;
        private bool disposed;
        internal bool Recording{get;}
        internal int Capacity{get;}
        internal CancellationToken Token{get;}
        internal TaskCompletionSource Released{get;}=new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal Lease(TvReceptionCapacity capacity,bool recording,CancellationToken token)
        {
            key=capacity.Key;Capacity=capacity.Limit;Recording=recording;
            cancellation=CancellationTokenSource.CreateLinkedTokenSource(token);
            Token=cancellation.Token;
        }
        internal void Preempt()
        {
            if(Recording)throw new InvalidOperationException(I18n.Diagnostic("A recording cannot be displaced by reproduction.", "7c41da4af4d1"));
            lock(cancellationGate)
            {
                if(disposed)return;
                stopping??=cancellation.CancelAsync();
            }
        }
        public void Dispose()
        {
            Task? pending;
            lock(cancellationGate)
            {
                if(disposed)return;
                disposed=true;
                pending=stopping;
            }
            lock(Pools)
            {
                if(Pools.TryGetValue(key,out var pool))
                {
                    pool.Active.Remove(this);
                    if(pool.Active.Count==0 && pool.Pending==null)Pools.Remove(key);
                }
            }
            if(pending==null)cancellation.Dispose();
            else _=pending.ContinueWith(task=>{_=task.Exception;cancellation.Dispose();},
                CancellationToken.None,TaskContinuationOptions.ExecuteSynchronously,TaskScheduler.Default);
            Released.TrySetResult();
        }
    }
}
