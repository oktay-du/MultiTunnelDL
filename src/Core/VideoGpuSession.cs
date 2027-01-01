namespace MultiTunnelDL.Core;

// One request for the lifetime of the filter, never one request per frame.
// The renderer remains on the UI thread. It explicitly acknowledges teardown.
internal sealed class VideoGpuSession
{
    private readonly CancellationTokenSource waiting=new();
    private readonly TaskCompletionSource<Task> drained=new(TaskCreationOptions.RunContinuationsAsynchronously);
    private volatile bool ready;
    private volatile string? error;
    private volatile string message="GPU requested for image improvement …";
    internal bool Ready=>ready && error==null && !drained.Task.IsCompleted;
    internal string? Error=>error;
    internal string? ReleaseError {get;private set;}
    internal string Message=>message;
    internal Task Completion {get;}

    internal VideoGpuSession(string device="auto",HttpClient? transport=null,TimeSpan? heartbeat=null)
    {
        var job=new JarvisGpu(new("video-live",Priority:"interactive",Device:device),
            new JarvisGpu.Feedback(text=>message=text),transport,heartbeat);
        Completion=Observe(job);
    }

    private async Task Observe(JarvisGpu job)
    {
        try
        {
            await job.Execute(async token=>{
                token.ThrowIfCancellationRequested();
                using var lost=token.Register(()=>{
                    if(!drained.Task.IsCompleted)error="Jarvis connection interrupted. Original image active.";
                });
                ready=true;
                // A heartbeat failure cannot release the job until the filter is removed.
                await drained.Task.Unwrap().ConfigureAwait(false);
                return true;
            },waiting.Token).ConfigureAwait(false);
        }
        catch(OperationCanceledException) when(drained.Task.IsCompleted){}
        catch(GpuJobException e)
        {
            error=e.Message;
            if(e.Code=="gpu_release_pending")ReleaseError=e.Message;
        }
        catch(Exception e) when(e is not OutOfMemoryException){error="GPU planning is not available.";}
        finally {ready=false;}
    }

    internal void End(Task rendererStopped)
    {
        if(!drained.TrySetResult(rendererStopped))return;
        if(!ready)waiting.Cancel();
        _=Completion.ContinueWith(_=>waiting.Dispose(),CancellationToken.None,
            TaskContinuationOptions.None,TaskScheduler.Default);
    }
}
