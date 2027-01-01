using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace MultiTunnelDL.Core;

// A private high-resolution timer for the active AWDL scheduler. This does
// not request a system-wide timer resolution or alter another process.
internal sealed class AwdlSchedulerTimer:WaitHandle
{
    private const uint HighResolution=2,TimerAccess=0x00100002;
    private AwdlSchedulerTimer(SafeWaitHandle handle)=>SafeWaitHandle=handle;

    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
    private static extern SafeWaitHandle CreateWaitableTimerEx(nint attributes,string? name,uint flags,uint access);
    [DllImport("kernel32.dll",SetLastError=true)]
    [return:MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWaitableTimerEx(SafeWaitHandle handle,in long due,int period,nint callback,
        nint context,nint wakeContext,uint tolerableDelay);

    internal static AwdlSchedulerTimer? Create()
    {
        if(!OperatingSystem.IsWindows())return null;
        try
        {
            var handle=CreateWaitableTimerEx(0,null,HighResolution,TimerAccess);
            if(!handle.IsInvalid)return new(handle);
            handle.Dispose();
        }
        catch(EntryPointNotFoundException){}
        return null;
    }

    internal bool WaitUntil(long microseconds,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        long due=-Math.Clamp(microseconds,100,4_000)*10;
        if(!SetWaitableTimerEx(SafeWaitHandle,in due,0,0,0,0,0))return false;
        int result=WaitAny([token.WaitHandle,this],20);
        token.ThrowIfCancellationRequested();
        return result==1;
    }
}
