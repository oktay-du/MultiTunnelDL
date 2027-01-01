using System.Security.Principal;

namespace MultiTunnelDL.Core;

// Hold session-local Windows handles only while the work exists. No files, services or persistent flags.
// Multiple players share the marker; the OS drops it after the final owner closes or exits.
internal static class PlaybackPriority
{
    internal const string Hint="Video is priority. Stop image improvement or try again after playback.";
    private static readonly object Gate=new();
    // Windows shares markers across processes. Unix uses in-process playback state.
    private static string MarkerPrefix()
    {
        if (!OperatingSystem.IsWindows()) return "local.";
        using var identity = WindowsIdentity.GetCurrent();
        return @"Local\MultiTunnelDL." + identity.User!.Value + ".";
    }
    private static readonly string Prefix = MarkerPrefix();
    private static readonly string Video=Prefix+"video-first",Text=Prefix+"text-model";
    private static int players,enhancing;
    internal static EventWaitHandle MarkModel()=>Mark(Text);
    internal static bool VideoActive=>Exists(Video);
    private static EventWaitHandle? active;
    private static readonly HashSet<CancellationTokenSource> requests=[];
    private static EventWaitHandle Mark(string name)=>new(true,EventResetMode.ManualReset,OperatingSystem.IsWindows() ? name : null);
    private static bool Exists(string name)
    {
        if (!OperatingSystem.IsWindows())
        {
            lock(Gate)return name==Video ? active!=null : requests.Count!=0;
        }
        if(!EventWaitHandle.TryOpenExisting(name,out var marker))return false;
        marker.Dispose();
        return true;
    }

    private sealed class Player(bool enhancement) : IDisposable
    {
        private int ended;
        public void Dispose()
        {
            if(Interlocked.Exchange(ref ended,1)!=0)return;
            lock(Gate)
            {
                if(enhancement)enhancing--;
                if(--players==0){active?.Dispose();active=null;}
                else Configure(AiPreferences.Load().ParallelVideoAndText);
            }
        }
    }
    internal static IDisposable StartVideo(bool enhancement=false)
    {
        lock(Gate)
        {
            var lease=new Player(enhancement);
            if(enhancement)enhancing++;
            players++;
            try{
                Configure(AiPreferences.Load().ParallelVideoAndText);
                // Shared Windows workload hosts are never ours to stop.
            }
            catch{lease.Dispose();throw;}
            return lease;
        }
    }

    internal static void Configure(bool parallel)
    {
        lock(Gate)
        {
            if(players==0)return;
            if(parallel && enhancing==0){active?.Dispose();active=null;return;}
            active??=Mark(Video);
            LocalAiBridge.ReleaseIdle();
            foreach(var item in requests)_=item.CancelAsync();
        }
    }

    internal static bool Draining
    {
        get{lock(Gate)return active!=null && Exists(Text);}
    }

    // Acquire the text marker before checking for video, closing the concurrent-start race.
    internal static async Task<T> Run<T>(CancellationToken token,Func<CancellationToken,Task<T>> inference)
    {
        token.ThrowIfCancellationRequested();
        using var running=Mark(Text);
        using var stop=CancellationTokenSource.CreateLinkedTokenSource(token);
        lock(Gate)
        {
            if(active!=null || Exists(Video))throw new FormatException(Hint);
            requests.Add(stop);
        }
        using var finished=new CancellationTokenSource();
        async Task WatchOtherPlayers()
        {
            try
            {
                while(!stop.IsCancellationRequested)
                {
                    await Task.Delay(100,finished.Token).ConfigureAwait(false);
                    if(!Exists(Video))continue;
                    await stop.CancelAsync().ConfigureAwait(false);
                    return;
                }
            }
            catch(OperationCanceledException) when(finished.IsCancellationRequested){}
        }
        var watcher=WatchOtherPlayers();
        try
        {
            var result=await inference(stop.Token).ConfigureAwait(false);
            stop.Token.ThrowIfCancellationRequested();
            return result;
        }
        catch(OperationCanceledException) when(!token.IsCancellationRequested && stop.IsCancellationRequested)
        {throw new FormatException(Hint);}
        finally
        {
            finished.Cancel();
            lock(Gate)requests.Remove(stop);
            await watcher.ConfigureAwait(false);
        }
    }
}
