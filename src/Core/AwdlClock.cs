using System.Diagnostics;

namespace MultiTunnelDL.Core;

// Time is represented as monotonic microseconds. AW numbers wrap at 16 bits,
// while the underlying local clock and elapsed window count do not.
internal static class AwdlTime
{
    internal const long Unit=1024,Aw=16*Unit,Window=4*Aw;
    internal static long Now()=>Stopwatch.GetElapsedTime(0,Stopwatch.GetTimestamp()).Ticks/10;
    internal static long FloorDiv(long value,long divisor)
    {
        long result=value/divisor;
        return value%divisor<0?result-1:result;
    }
    internal static long CaptureTime(uint seconds,uint microseconds)
    {
        long now=Now();
        if(microseconds>=1_000_000)return now-1_000_000;
        long utc=(DateTime.UtcNow.Ticks-DateTime.UnixEpoch.Ticks)/10;
        long age=utc-((long)seconds*1_000_000+microseconds);
        // Packet capture timestamps use the OS wall clock. A clock change
        // must never move the monotonic AWDL scheduler by seconds.
        return age is >=-2_000 and <=250_000?now-Math.Max(0,age):now-1_000_000;
    }
}

internal readonly record struct AwdlWindow(long Start,ushort Counter)
{
    internal int Slot=>Counter/4%16;
    internal long Remaining(long now)=>Start+AwdlTime.Window-now;
}

internal sealed class AwdlWindowClock
{
    private long start;
    private ushort counter;
    internal AwdlWindowClock(long start,ushort counter=0)=>Reset(start,counter);
    internal void Reset(long timestamp,ushort aw)
    {
        start=timestamp;counter=(ushort)(aw&0xfffc);
    }
    internal AwdlWindow At(long now)
    {
        long elapsed=AwdlTime.FloorDiv(now-start,AwdlTime.Window);
        return new(start+elapsed*AwdlTime.Window,unchecked((ushort)(counter+elapsed*4)));
    }
    internal AwdlTiming Timing(long now,byte[] channels)
    {
        var window=At(now);
        ushort current=unchecked((ushort)(window.Counter+(now-window.Start)/AwdlTime.Aw));
        ushort remaining=(ushort)Math.Clamp((window.Remaining(now)+AwdlTime.Unit-1)/AwdlTime.Unit,1,64);
        return new(current,remaining,16,4,channels);
    }
    internal long Align(AwdlWindow remote,long now,bool changed)
    {
        var local=At(now);
        long error=remote.Start-local.Start;
        if(changed||remote.Counter!=local.Counter||Math.Abs(error)>AwdlTime.Aw)
            Reset(remote.Start,remote.Counter);
        else if(Math.Abs(error)>256)
            start+=Math.Clamp(error/2,-2_048,2_048);
        return error;
    }
}

// An isolated bad or delayed advertisement must not move the local clock.
// A real peer clock reset is accepted after a second consistent observation.
internal sealed class AwdlPeerClock
{
    private sealed record Sample(long Anchor,ushort Base,long Received);
    private Sample? current,pending;
    internal int Observations{get;private set;}
    internal long JitterUs{get;private set;}=1024;
    internal bool Ready=>current!=null&&Observations>=2;
    internal bool Observe(AwdlTiming timing,long captured,int transmitDelay)
    {
        long shift=transmitDelay is >=0 and <=32_000?transmitDelay:0;
        var sample=new Sample(timing.Anchor(captured-shift),timing.BaseCounter,captured);
        if(current==null){Accept(sample,1,1024);return true;}
        if(sample.Received<=current.Received)return false;
        if(Continuous(current,sample,out long error))
        {
            long jitter=Math.Clamp((JitterUs*3+Math.Abs(error))/4,512,12_000);
            // Smooth small timing errors without letting old observations
            // accumulate a permanent phase shift.
            long predicted=current.Anchor+Delta(current,sample)*AwdlTime.Aw;
            sample=sample with{Anchor=predicted+Math.Clamp(error/2,-4_096,4_096)};
            Accept(sample,Math.Min(Observations+1,1024),jitter);return true;
        }
        if(pending!=null&&sample.Received>pending.Received&&Continuous(pending,sample,out error))
        {
            Accept(sample,2,Math.Clamp(Math.Abs(error),1024,12_000));return true;
        }
        pending=sample;return false;
    }
    private static int Delta(Sample old,Sample next)=>unchecked((short)(next.Base-old.Base));
    private static bool Continuous(Sample old,Sample next,out long error)
    {
        int advance=Delta(old,next);
        error=next.Anchor-old.Anchor-advance*AwdlTime.Aw;
        return advance>=0&&advance%4==0&&Math.Abs(error)<=12_000;
    }
    private void Accept(Sample sample,int observations,long jitter)
    {
        current=sample;pending=null;Observations=observations;JitterUs=jitter;
    }
    internal AwdlWindow At(long now)
    {
        var sample=current??throw new InvalidOperationException(I18n.Diagnostic("AWDL peer time base is missing.", "abead9c33410"));
        long count=AwdlTime.FloorDiv(now-sample.Anchor,AwdlTime.Window);
        return new(sample.Anchor+count*AwdlTime.Window,unchecked((ushort)(sample.Base+count*4)));
    }
}
