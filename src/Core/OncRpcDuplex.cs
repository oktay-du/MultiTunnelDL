using System.Buffers.Binary;

namespace MultiTunnelDL.Core;

// NFSv4.1 callbacks arrive on the already established TCP connection,
// including while the fore channel is waiting for a different response.
internal sealed class OncRpcDuplex:IAsyncDisposable
{
    private readonly Stream stream;
    private readonly Func<bool> allowed;
    private readonly Func<byte[],byte[]> callback;
    private readonly CancellationTokenSource stop=new();
    private readonly SemaphoreSlim writes=new(1,1);
    private readonly object gate=new();
    private readonly Task reader;
    private TaskCompletionSource<byte[]>? pending;
    private uint expected;
    private Exception? failure;
    private int disposed;
    internal bool Available=>!stop.IsCancellationRequested&&Volatile.Read(ref disposed)==0&&!reader.IsCompleted;
    internal OncRpcDuplex(Stream stream,Func<bool> allowed,Func<byte[],byte[]> callback)
    {
        this.stream=stream;this.allowed=allowed;this.callback=callback;reader=Task.Run(Read);
    }
    private async Task Send(byte[] packet,CancellationToken token)
    {
        await writes.WaitAsync(token).ConfigureAwait(false);
        try
        {
            if(!allowed())throw new IOException(I18n.Diagnostic("RPC return channel was revoked.", "b7cc1eb9cb30"));
            await OncRpcServer.Send(stream,packet,token).ConfigureAwait(false);
        }
        finally{writes.Release();}
    }
    internal async Task<byte[]> Exchange(uint xid,byte[] packet,CancellationToken token)
    {
        var completion=new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock(gate)
        {
            if(failure!=null||!Available)throw new IOException(I18n.Diagnostic("RPC return channel is no longer available.", "a0b9297f5271"),failure);
            if(pending!=null)throw new IOException(I18n.Diagnostic("An RPC request is already underway.", "4b865d684822"));
            expected=xid;pending=completion;
        }
        try
        {
            using var owner=CancellationTokenSource.CreateLinkedTokenSource(token,stop.Token);
            await Send(packet,owner.Token).ConfigureAwait(false);
            return await completion.Task.WaitAsync(owner.Token).ConfigureAwait(false);
        }
        finally{lock(gate)if(pending==completion)pending=null;}
    }
    private async Task Read()
    {
        try
        {
            while(!stop.IsCancellationRequested)
            {
                var packet=await OncRpcServer.Receive(stream,stop.Token,8).ConfigureAwait(false);
                if(!allowed())throw new IOException(I18n.Diagnostic("RPC return channel was revoked.", "b7cc1eb9cb30"));
                uint xid=BinaryPrimitives.ReadUInt32BigEndian(packet),kind=BinaryPrimitives.ReadUInt32BigEndian(packet.AsSpan(4));
                if(kind==1)
                {
                    lock(gate)
                    {
                        if(pending==null||xid!=expected)throw new IOException(I18n.Diagnostic("Unknown ONC-RPC response on the return channel.", "aac3ba2ee67c"));
                        pending.TrySetResult(packet);
                    }
                }
                else if(kind==0)
                {
                    byte[] answer;
                    try{answer=callback(packet);}
                    catch(OncRpcServer.AuthException){answer=OncRpcServer.Denied(xid);}
                    catch(Exception error)when(error is IOException or FormatException or ArgumentException)
                    {answer=OncRpcServer.Error(xid,4);}
                    using var deadline=CancellationTokenSource.CreateLinkedTokenSource(stop.Token);deadline.CancelAfter(TimeSpan.FromSeconds(10));
                    await Send(answer,deadline.Token).ConfigureAwait(false);
                }
                else throw new IOException(I18n.Diagnostic("Invalid ONC-RPC message type.", "71e0aaf8557a"));
            }
        }
        catch(OperationCanceledException)when(stop.IsCancellationRequested){}
        catch(Exception error)when(error is not OutOfMemoryException)
        {lock(gate){failure=error;pending?.TrySetException(error);}}
        finally
        {
            lock(gate)pending?.TrySetCanceled();
            await stop.CancelAsync().ConfigureAwait(false);
        }
    }
    public async ValueTask DisposeAsync()
    {
        if(Interlocked.Exchange(ref disposed,1)!=0)return;
        await stop.CancelAsync().ConfigureAwait(false);
        await stream.DisposeAsync().ConfigureAwait(false);
        await reader.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        stop.Dispose();
    }
}
