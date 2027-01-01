using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace MultiTunnelDL.Core;

// One warm worker per interactive surface. The caller holds the per-user GPU slot
// for the whole exchange. One-shot CLI requests never leave a background server.
public static partial class LocalAiBridge
{
    static readonly object CacheLock=new();
    static long epoch;
    static int surfaces;
    static WorkerSession? spare;
    static long expires;
    static readonly TimeSpan IdleLimit=TimeSpan.FromSeconds(15);

    sealed class Surface : IDisposable
    {
        int closed;
        public void Dispose(){
            if(Interlocked.Exchange(ref closed,1)!=0)return;
            lock(CacheLock)surfaces--;
            ReleaseIdle();
        }
    }
    internal static IDisposable OpenSurface(){
        lock(CacheLock)surfaces++;
        return new Surface();
    }

    internal static void ReleaseIdle(){
        WorkerSession? old;
        lock(CacheLock){
            epoch++;
            old=spare;
            spare=null;
        }
        if(old!=null)_=Task.Run(old.Dispose);
    }

    static async Task WatchIdle(WorkerSession worker){
        while(true){
            await Task.Delay(200).ConfigureAwait(false);
            lock(CacheLock){
                if(spare!=worker)return;
                try{
                    if(Environment.TickCount64<expires && !worker.Child.HasExited &&
                       !PlaybackPriority.VideoActive && !AiPreferences.Load().LocalDisabled &&
                       !LocalUsers.Locked && !OfflineTestGuard.IsSealed &&
                       (worker.Key!=Phi || AiPreferences.Load().TextModel==Phi) &&
                       !worker.OtherRequest())continue;
                }catch(Exception e) when(e is not OutOfMemoryException){}
                spare=null;
            }
            worker.Dispose();
            return;
        }
    }

    internal sealed class SelectionExpired : Exception {}

    sealed class WorkerSession : IDisposable
    {
        internal readonly string Key;
        internal readonly Process Child;
        readonly EventWaitHandle marker;
        readonly string slotName;
        internal WorkerSession(string key,ProcessStartInfo info){
            Key=key;
            slotName = WindowsGpuSlot();
            marker=PlaybackPriority.MarkModel();
            try{
                info.StandardInputEncoding=new UTF8Encoding(false);
                info.StandardOutputEncoding=Encoding.UTF8;
                OfflineTestGuard.RequireLive();
                Child=Process.Start(info)??throw new IOException();
                _=Child.StandardError.BaseStream.CopyToAsync(Stream.Null);
            }catch{marker.Dispose();throw;}
        }
        internal bool OtherRequest(){
            if(!OperatingSystem.IsWindows() || localGpuOwner!=0 || !EventWaitHandle.TryOpenExisting(slotName,out var handle))return false;
            handle.Dispose();
            return true;
        }
        public void Dispose(){
            try{
                try{Child.StandardInput.Close();}catch(IOException){}
                if(!Child.WaitForExit(1000)){Stop(Child);Child.WaitForExit(3000);}
            }catch(InvalidOperationException){}
            finally{Child.Dispose();marker.Dispose();}
        }
        internal async Task<string> Exchange(string request,CancellationToken ct,bool shortSelection){
            long? deadline=shortSelection?Environment.TickCount64+25000:null;
            await Child.StandardInput.WriteLineAsync(request.AsMemory(),ct).ConfigureAwait(false);
            await Child.StandardInput.FlushAsync(ct).ConfigureAwait(false);
            while(true){
                var read=Child.StandardOutput.ReadLineAsync(ct).AsTask();
                while(Key!=Phi && !read.IsCompleted){
                    await Task.WhenAny(read,Task.Delay(300,ct)).ConfigureAwait(false);
                    Guard(ct);
                }
                string? line;
                if(deadline is long until){
                    // Include a stalled model start in the overall short-excerpt budget.
                    var remaining=TimeSpan.FromMilliseconds(Math.Max(0,until-Environment.TickCount64));
                    try{line=await read.WaitAsync(remaining,ct).ConfigureAwait(false);}
                    catch(TimeoutException){Guard(ct);throw new SelectionExpired();}
                }else line=Key==Phi?await read.WaitAsync(TimeSpan.FromSeconds(150),ct).ConfigureAwait(false):
                    await read.WaitAsync(ct).ConfigureAwait(false);
                if(line==null || line.Length>131072)throw new IOException(I18n.Diagnostic("The modeling process is ended.", "80181555edf4"));
                if(line=="+"){
                    if(deadline is long end)deadline=Math.Min(end,Environment.TickCount64+15000);
                    continue;
                }
                return JsonSerializer.Deserialize<string>(line)??throw new InvalidDataException();
            }
        }
    }

    static async Task<string> Exchange(string key,ProcessStartInfo info,string request,CancellationToken ct,bool shortSelection=false){
        Guard(ct);
        WorkerSession? worker;
        long current;
        lock(CacheLock){
            worker=spare;
            spare=null;
            current=epoch;
        }
        if(worker!=null && (worker.Key!=key || worker.Child.HasExited || Environment.TickCount64>=expires)){
            worker.Dispose();worker=null;
        }
        if(worker==null){Guard(ct);worker=new WorkerSession(key,info);}
        bool reuse=false;
        try{
            Guard(ct);
            var result=await worker.Exchange(request,ct,shortSelection).ConfigureAwait(false);
            Guard(ct);
            if(PlaybackPriority.VideoActive)throw new FormatException(PlaybackPriority.Hint);
            lock(CacheLock){
                if(surfaces>0 && epoch==current && !AiPreferences.Load().UsesScheduler){
                    expires=Environment.TickCount64+(long)IdleLimit.TotalMilliseconds;
                    spare=worker;reuse=true;
                }
            }
            if(reuse)_=WatchIdle(worker);
            return result;
        }catch(TimeoutException){
            throw new NotSupportedException(key==Phi?I18n.Diagnostic("Phi Silica has not reported any progress for 150 seconds.", "526b239d7b52"):I18n.Diagnostic("The local model helper does not answer.", "efc4619a56ab"));
        }finally{if(!reuse)worker.Dispose();}
    }
}
