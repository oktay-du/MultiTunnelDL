namespace MultiTunnelDL.Core;

// Rendezvous for one shared PTP media boundary. Each selected receiver gets
// its own RTP timestamp and encryption, while the presentation time is common.
internal sealed class AirPlayGroupAnchor(int memberCount,string? groupId=null)
{
    private readonly object gate=new();
    private readonly TaskCompletionSource<long> time=new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource confirmed=new(TaskCreationOptions.RunContinuationsAsynchronously);
    private ulong? identity;
    private int arrived,accepted;
    internal string GroupId{get;}=groupId??Guid.NewGuid().ToString("D").ToUpperInvariant();
    internal Task Confirmed=>confirmed.Task;

    internal async Task<long> Anchor(AirPlayPtpMaster clock,Func<long,CancellationToken,Task> send,CancellationToken token)
    {
        try
        {
            lock(gate)
            {
                if(identity.HasValue&&identity.Value!=clock.Identity)
                    throw new IOException(I18n.Diagnostic("The AirPlay group has different PTP timers.", "0909aee825e8"));
                identity=clock.Identity;
                if(++arrived>memberCount)throw new IOException(I18n.Diagnostic("Too many AirPlay group participants.", "4986a02a2b67"));
                if(arrived==memberCount)time.TrySetResult(checked(clock.Nanoseconds+4500000000L));
            }
            long target=await time.Task.WaitAsync(token).ConfigureAwait(false);
            while(true)
            {
                try{await send(target,token).ConfigureAwait(false);break;}
                catch(AirPlayResponseException error)when(error.Status is 400 or 409 or 455)
                {
                    if(target-clock.Nanoseconds<1200000000L)throw;
                    await Task.Delay(300,token).ConfigureAwait(false);
                }
            }
            lock(gate)
            {
                if(target-clock.Nanoseconds<500000000L)
                    throw new IOException(I18n.Diagnostic("An AirPlay group device confirms the joint start too late.", "454bf17ed2f7"));
                if(++accepted==memberCount)confirmed.TrySetResult();
            }
            await confirmed.Task.WaitAsync(token).ConfigureAwait(false);
            return target;
        }
        catch(Exception error){Fail(error);throw;}
    }

    internal void Fail(Exception error)
    {
        time.TrySetException(error);confirmed.TrySetException(error);
        // A preparation can fail before the other member reaches its barrier.
        // Observe both faulted tasks even if nobody subsequently waits on them.
        _=time.Task.Exception;_=confirmed.Task.Exception;
    }
}
