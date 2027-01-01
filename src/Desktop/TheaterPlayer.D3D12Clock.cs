using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using MultiTunnelDL.Core;

internal sealed partial class TheaterPlayer
{
    private sealed partial class RtxStream
    {
        private sealed record DecoderClockSample(double Position,double AudioPosition,long Timestamp,bool Paused,bool Blocked);
        private DecoderClockSample? decoderClockSample;
        private volatile string? decoderClockFailure;
        private double decoderDisplayHz;

        private void SampleDecoderClock()
        {
            var timer=Stopwatch.StartNew();
            long refreshAt=0;
            bool trace=Environment.GetEnvironmentVariable("MTDL_XESS_TRACE")=="1";
            try{
                while(!stop.IsCancellationRequested){
                    long now=timer.ElapsedMilliseconds;
                    bool blocked=Is("seeking") || Is("paused-for-cache") || Is("eof-reached");
                    bool paused=Is("pause");
                    if(read(ctx,"time-pos",5,out long bits)>=0){
                        double position=BitConverter.Int64BitsToDouble(bits);
                        if(double.IsFinite(position) && position>=0){
                            double audioPosition=read(ctx,"audio-pts",5,out long audioBits)>=0
                                ?BitConverter.Int64BitsToDouble(audioBits):double.NaN;
                            Volatile.Write(ref decoderClockSample,new DecoderClockSample(position,audioPosition,
                                Stopwatch.GetTimestamp(),paused,blocked));
                        }
                    }
                    if(now>=refreshAt){
                        long policyChecked=Stopwatch.GetTimestamp();
                        AiPreferences.RequireLocal();
                        if(trace && Stopwatch.GetElapsedTime(policyChecked).TotalMilliseconds>20)
                            Console.Error.WriteLine($"clocktrace policyMs={Stopwatch.GetElapsedTime(policyChecked).TotalMilliseconds:F2}");
                        if(GetValue("width")!=width || GetValue("height")!=height ||
                           Math.Abs(GetValue("container-fps")-1000/frameMs)>.25){
                            decoderClockFailure="Formatwechsel";
                            return;
                        }
                        if((GetValue("sid")>0 && Is("sub-visibility")) || GetValue("vid")!=1 ||
                           Math.Abs(GetValue("speed")-1)>.001){
                            decoderClockFailure=I18n.Get("Replay mode modified", "375ad9564c5a");
                            return;
                        }
                        RefreshGeometry();
                        double hz=GetValue("display-fps");
                        if(hz is >=20 and <=1000)Volatile.Write(ref decoderDisplayHz,hz);
                        refreshAt=now+300;
                    }
                    stop.Token.WaitHandle.WaitOne(6);
                }
            }catch(FormatException error){
                decoderClockFailure=error.Message;
            }catch(Exception error) when(error is not OutOfMemoryException){
                decoderClockFailure=I18n.Get("Media watch not available", "4b56b352ed2c");
            }
        }

        private sealed class DecoderFrameTimer : IDisposable
        {
            private const uint HighResolution=2;
            private const uint TimerModifyState=0x0002, Synchronize=0x00100000;
            private readonly SafeWaitHandle timer=CreateWaitableTimerExW(0,null,HighResolution,TimerModifyState|Synchronize);
            private readonly nint playbackTask;

            internal DecoderFrameTimer()
            {
                uint index=0;
                playbackTask=AvSetMmThreadCharacteristicsW("Playback",ref index);
            }

            internal void Wait(long deadline)
            {
                double milliseconds=Math.Clamp(Stopwatch.GetElapsedTime(Stopwatch.GetTimestamp(),deadline).TotalMilliseconds,.1,5);
                long due=-(long)(milliseconds*10_000);
                if(!timer.IsInvalid && SetWaitableTimer(timer,ref due,0,0,0,false)){
                    WaitForSingleObject(timer,10);
                    return;
                }
                Thread.Sleep(1);
            }

            public void Dispose()
            {
                timer.Dispose();
                if(playbackTask!=0)AvRevertMmThreadCharacteristics(playbackTask);
            }

            [DllImport("kernel32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
            private static extern SafeWaitHandle CreateWaitableTimerExW(nint attributes,string? name,uint flags,uint access);
            [DllImport("kernel32.dll")]
            private static extern bool SetWaitableTimer(SafeWaitHandle timer,ref long due,int period,nint callback,nint argument,bool resume);
            [DllImport("kernel32.dll")]
            private static extern uint WaitForSingleObject(SafeWaitHandle timer,uint milliseconds);
            [DllImport("avrt.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
            private static extern nint AvSetMmThreadCharacteristicsW(string name,ref uint index);
            [DllImport("avrt.dll")]
            private static extern bool AvRevertMmThreadCharacteristics(nint handle);
        }

        // mpv continues to drive audio, seeking and pause. Its position can
        // repeat or arrive late while its video thread is busy. A bounded
        // monotonic schedule supplies each CFR timestamp to the GPU decoder.
        private sealed class DecoderCadence
        {
            private double next=double.NaN;
            private long due;
            internal long Deadline=>due;
            internal void Reset(){next=double.NaN;due=0;}

            internal bool Select(DecoderClockSample sample,double interval,double previous,int presentDelay,out double position,out bool reset)
            {
                long now=Stopwatch.GetTimestamp();
                double age=Stopwatch.GetElapsedTime(sample.Timestamp,now).TotalSeconds;
                position=sample.Position;
                reset=false;
                if(sample.Paused){Reset();return true;}
                if(!double.IsFinite(previous) || !double.IsFinite(next) ||
                    Math.Abs(sample.Position-previous)>.25){
                    next=position;due=now;
                    reset=true;
                }
                if(now<due)return false;
                double late=Stopwatch.GetElapsedTime(due,now).TotalSeconds;
                if(late>Math.Max(.125,interval*3)){
                    next+=Math.Floor(late/interval)*interval;
                    due=now;
                    reset=true;
                }
                position=next;
                // A single late sample never stretches either present.
                // Apply only a small phase correction when the clocks
                // repeatedly differ by more than one source interval.
                double master=double.IsFinite(sample.AudioPosition) && Math.Abs(sample.AudioPosition-sample.Position)<.20
                    ?sample.AudioPosition+Math.Clamp(presentDelay,0,80)/1000d:sample.Position;
                double error=master+Math.Min(age,.10)-position;
                double correction=Math.Clamp(error*.035,-.001,.001);
                next=position+interval;
                due+=(long)((interval-correction)*Stopwatch.Frequency);
                return true;
            }
        }
    }
}
