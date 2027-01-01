using System.Buffers.Binary;
using System.Diagnostics;
using System.Security.Cryptography;

namespace MultiTunnelDL.Core;

public sealed record AndroidAutoMicrophoneStatus(bool Available=false,bool Enabled=false,bool Requested=false,bool Capturing=false,
    int SampleRate=16000,long Packets=0,long Dropped=0,int Unacknowledged=0,string? Issue=null);

// The classic GAL AV-input service is independent from the incoming media
// channels. The selected microphone is opened only after the phone's request.
internal sealed class AndroidAutoMicrophone(CarlinkMicSource source,Func<bool> allowed,
    Func<ushort,byte[],CancellationToken,Task> send,CancellationToken owner):IAsyncDisposable
{
    private sealed record AudioBlock(long Timestamp,byte[] Pcm);
    private readonly object gate=new();
    private readonly SemaphoreSlim actions=new(1,1);
    private readonly Queue<AudioBlock> queue=new();
    private AndroidAutoMicrophoneStatus status=new(Available:true,Enabled:true);
    private CancellationTokenSource? captureStop;
    private Task? capture;
    private bool opened,disposed;
    private int session=-1,maximumUnacknowledged,unacknowledged;
    private long lastTimestamp;
    private static byte[] Reply(int session,int value)=>NearbyWire.Write([NearbyWire.Integer(1,session),NearbyWire.Integer(2,value)]);
    internal AndroidAutoMicrophoneStatus View(){lock(gate)return status;}
    private void Update(Func<AndroidAutoMicrophoneStatus,AndroidAutoMicrophoneStatus> change){lock(gate)status=change(status);}

    internal async Task Request(bool open,int window,CancellationToken token)
    {
        await actions.WaitAsync(token).ConfigureAwait(false);
        try
        {
            if(disposed)return;
            if(!open)
            {
                opened=false;await StopCapture().ConfigureAwait(false);
                Update(current=>current with{Requested=false,Capturing=false,Unacknowledged=0});
                await send(0x8006,Reply(Math.Max(0,session),0),token).ConfigureAwait(false);
                return;
            }
            if(!View().Enabled||!allowed())
            {
                opened=false;await StopCapture().ConfigureAwait(false);
                Update(current=>current with{Requested=false,Unacknowledged=0});
                await send(0x8006,Reply(Math.Max(0,session),1),token).ConfigureAwait(false);
                return;
            }
            if(opened&&capture is {IsCompleted:false})
            {
                await send(0x8006,Reply(session,0),token).ConfigureAwait(false);return;
            }
            await StopCapture().ConfigureAwait(false);
            session=session==int.MaxValue?0:session+1;
            maximumUnacknowledged=window==0?0:Math.Clamp(window,1,32);
            unacknowledged=0;lastTimestamp=0;
            bool ready=await StartCapture(token).ConfigureAwait(false);
            opened=ready;
            Update(current=>current with{Requested=ready,Unacknowledged=0});
            await send(0x8006,Reply(session,ready?0:1),token).ConfigureAwait(false);
        }
        finally{actions.Release();}
    }

    internal async Task<bool> SetEnabled(bool enabled,CancellationToken token)
    {
        await actions.WaitAsync(token).ConfigureAwait(false);
        try
        {
            if(disposed||enabled&&!allowed())return false;
            Update(current=>current with{Enabled=enabled});
            if(!enabled)await StopCapture().ConfigureAwait(false);
            else if(opened&&(capture==null||capture.IsCompleted))
            {
                await StopCapture().ConfigureAwait(false);
                if(!await StartCapture(token).ConfigureAwait(false))return false;
            }
            return true;
        }
        finally{actions.Release();}
    }

    internal async Task Ack(int id,int count,CancellationToken token)
    {
        await actions.WaitAsync(token).ConfigureAwait(false);
        try
        {
            if(id!=session||count<1||!opened)return;
            unacknowledged=Math.Max(0,unacknowledged-count);
            Update(current=>current with{Unacknowledged=unacknowledged});
        }
        finally{actions.Release();}
    }

    internal async Task Drain(CancellationToken token)
    {
        await actions.WaitAsync(token).ConfigureAwait(false);
        try
        {
            if(disposed||!opened||!View().Enabled||!allowed())return;
            if(capture is {IsCompleted:true})
            {
                await StopCapture().ConfigureAwait(false);
                Update(current=>current with{Issue=current.Issue??"Microphone recording has been terminated."});
                return;
            }
            for(int i=0;i<4&&(maximumUnacknowledged==0||unacknowledged<maximumUnacknowledged);i++)
            {
                AudioBlock? block;
                lock(gate){block=queue.Count==0?null:queue.Dequeue();}
                if(block==null)break;
                byte[] packet=new byte[8+block.Pcm.Length];
                try
                {
                    if(!allowed())return;
                    lastTimestamp=Math.Max(lastTimestamp+1,block.Timestamp);
                    BinaryPrimitives.WriteInt64BigEndian(packet,lastTimestamp);
                    block.Pcm.CopyTo(packet,8);
                    using var deadline=CancellationTokenSource.CreateLinkedTokenSource(token,owner);
                    deadline.CancelAfter(TimeSpan.FromMilliseconds(500));
                    await send(0,packet,deadline.Token).ConfigureAwait(false);
                    if(maximumUnacknowledged>0)unacknowledged++;
                    Update(current=>current with{Packets=current.Packets+1,Unacknowledged=unacknowledged});
                }
                finally{CryptographicOperations.ZeroMemory(block.Pcm);CryptographicOperations.ZeroMemory(packet);}
            }
        }
        finally{actions.Release();}
    }

    private async Task<bool> StartCapture(CancellationToken token)
    {
        captureStop=CancellationTokenSource.CreateLinkedTokenSource(owner);
        var ready=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationToken cancellation=captureStop.Token;
        Update(current=>current with{Issue=null,Capturing=false});
        capture=Task.Run(()=>Capture(ready,cancellation),CancellationToken.None);
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(token,owner);
        timeout.CancelAfter(TimeSpan.FromSeconds(5));
        try
        {
            bool success=await ready.Task.WaitAsync(timeout.Token).ConfigureAwait(false);
            if(!success)await StopCapture().ConfigureAwait(false);
            return success;
        }
        catch(OperationCanceledException)
        {
            await StopCapture().ConfigureAwait(false);
            token.ThrowIfCancellationRequested();owner.ThrowIfCancellationRequested();
            Update(current=>current with{Issue="The selected microphone does not provide any audio data."});return false;
        }
    }

    private async Task Capture(TaskCompletionSource<bool> ready,CancellationToken token)
    {
        try
        {
            OfflineTestGuard.RequireLive("Android car microphone");
            using var stop=CancellationTokenSource.CreateLinkedTokenSource(token);
            using var job=ManagedHelperProcess.CreateJob();
            using var process=ManagedHelperProcess.Start(CarlinkMicrophone.CaptureCommand(source,16000),"The microphone could not be opened.",job);
            using var kill=stop.Token.Register(()=>{try{job.Dispose();}catch(ObjectDisposedException){}});
            var errors=process.StandardError.BaseStream.CopyToAsync(Stream.Null,stop.Token);
            try
            {
                while(allowed()&&!stop.IsCancellationRequested)
                {
                    byte[] pcm=new byte[1280]; // 40 ms · 16 kHz · mono · signed little-endian
                    bool queued=false;
                    try
                    {
                        using var deadline=CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
                        deadline.CancelAfter(TimeSpan.FromSeconds(3));
                        await process.StandardOutput.BaseStream.ReadExactlyAsync(pcm,deadline.Token).ConfigureAwait(false);
                        if(!allowed()||stop.IsCancellationRequested)break;
                        long time=Math.Max(0,DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()*1000L-40000);
                        lock(gate)
                        {
                            if(queue.Count>=5)
                            {
                                CryptographicOperations.ZeroMemory(queue.Dequeue().Pcm);
                                status=status with{Dropped=status.Dropped+1};
                            }
                            queue.Enqueue(new(time,pcm));queued=true;status=status with{Capturing=true};
                        }
                        ready.TrySetResult(true);
                    }
                    finally{if(!queued)CryptographicOperations.ZeroMemory(pcm);}
                }
            }
            finally
            {
                await stop.CancelAsync().ConfigureAwait(false);
                await errors.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            }
        }
        catch(OperationCanceledException)when(token.IsCancellationRequested){}
        catch(Exception error)when(error is IOException or OperationCanceledException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {Update(current=>current with{Issue="Microphone: "+TvLibrary.Title(error.Message,140)});}
        finally{ready.TrySetResult(false);Update(current=>current with{Capturing=false});}
    }

    private async Task StopCapture()
    {
        var cancellation=captureStop;var work=capture;captureStop=null;capture=null;
        if(cancellation!=null)
        {
            await cancellation.CancelAsync().ConfigureAwait(false);
            if(work!=null)await work.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            cancellation.Dispose();
        }
        lock(gate)
        {
            while(queue.Count>0)CryptographicOperations.ZeroMemory(queue.Dequeue().Pcm);
            status=status with{Capturing=false};
        }
    }

    internal async Task Close(CancellationToken token)
    {
        await actions.WaitAsync(token).ConfigureAwait(false);
        try
        {
            opened=false;unacknowledged=0;
            await StopCapture().ConfigureAwait(false);
            Update(current=>current with{Requested=false,Unacknowledged=0});
        }
        finally{actions.Release();}
    }

    public async ValueTask DisposeAsync()
    {
        await actions.WaitAsync().ConfigureAwait(false);
        try
        {
            if(disposed)return;disposed=true;opened=false;
            await StopCapture().ConfigureAwait(false);
            Update(current=>current with{Enabled=false,Requested=false,Unacknowledged=0});
        }
        finally{actions.Release();}
    }
}
