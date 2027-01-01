using System.Diagnostics;
using System.Runtime.InteropServices;

internal sealed partial class TheaterPlayer
{
    private sealed partial class RtxStream
    {
        private readonly WandCadence cadence=new();
        private readonly double[] fractions=new double[8];
        private byte[] history=[],older=[],newer=[],middle=[],synth=[];
        private readonly byte[][] multi=[[],[],[]];
        private bool historyValid;
        internal volatile int Projected,Held;
        // The test can attach a read-only observer. Timestamp after the actual
        // blit, independently of UI polling, audio sampling or a window resize.
        internal Action<long,double,int>? ObserveOutput {get;set;}
        private long lastPresentedTicks,lastPresentedPosition;
        internal double? PresentedTime
        {
            get
            {
                long ticks=Volatile.Read(ref lastPresentedTicks);
                if(ticks<=0 || Stopwatch.GetElapsedTime(ticks)>TimeSpan.FromSeconds(1))return null;
                return BitConverter.Int64BitsToDouble(Volatile.Read(ref lastPresentedPosition));
            }
        }
        private void Presented(long timestamp,double position,int kind)
        {
            if(double.IsFinite(position) && position>=0)
            {
                Volatile.Write(ref lastPresentedPosition,BitConverter.DoubleToInt64Bits(position));
                Volatile.Write(ref lastPresentedTicks,timestamp);
            }
            ObserveOutput?.Invoke(timestamp,position,kind);
        }
        private int oldW,oldH;
        private double oldRate,origin;
        private static double ClockMs=>Stopwatch.GetTimestamp()*(1000d/Stopwatch.Frequency);
        internal volatile int Synthesized,Skipped,SceneCuts;
        internal volatile int CpuTime;
        internal double OutputRate,DetectedHz;

        private void ResetCadence()
        {
            cadence.Reset();
            oldRate=origin=0;
            oldW=oldH=0;historyValid=false;
        }

        // Called after FinishRealFrame. All inputs to the pending task live in
        // owned buffers. Neither a native pointer nor a shared texture escapes.
        private int ScheduleCadence(nint pixels,int w,int h,bool pair,bool midpoint,
            double spacing,double target,DesktopAppearance settings,double sourcePts=double.NaN)
        {
            int length=checked(w*h*4);
            if(newer.Length<length){
                history=new byte[length];older=new byte[length];newer=new byte[length];middle=new byte[length];synth=new byte[length];
                ResetCadence();
            }
            (history,older,newer)=(older,newer,history);
            Marshal.Copy(pixels,newer,0,length);
            bool reset=!pair || w!=oldW || h!=oldH || Math.Abs(target-oldRate)>.01;
            bool cut=!reset && settings.WandCutGuard &&
                ((fg && !midpoint) || WandInterpolation.Cut(older,newer,length));
            oldW=w;oldH=h;oldRate=target;
            bool project=cut && historyValid && settings.PredictMotion;
            historyValid=!cut && !reset;
            if(reset){
                cadence.Reset();origin=0;
                Present(newer,w,h);
                Presented(Stopwatch.GetTimestamp(),sourcePts,0);
                return 0;
            }
            bool mfg=backend>=3;
            if(midpoint && mfg){
                for(int k=0;k<backend-1;k++){
                    if(multi[k].Length<length)multi[k]=new byte[length];
                    Marshal.Copy(pixels+(k+1)*length,multi[k],0,length);
                }
            }else if(midpoint)Marshal.Copy(pixels+length,middle,0,length);
            double period=1000/target;
            int n=cadence.Next(spacing/period,fractions);
            double now=ClockMs;
            // Discipline the presentation clock against the decoder. Never
            // let one scheduling hiccup accumulate into a permanent A/V delay.
            if(!settings.WandPacing || origin==0 || Math.Abs(origin-now)>spacing*.65)origin=now;
            else origin+=Math.Clamp((now-origin)*.08,-.5,.5);
            double start=origin;
            origin+=spacing;
            double lead=Math.Min(period*.52,spacing*.33);
            if(cut)SceneCuts++;
            pending=Task.Run(()=>{
                double cpu=0;
                for(int i=0;i<n;i++){
                    if(stop.IsCancellationRequested || LocalSessionGuard.Covered)return;
                    double phase=fractions[i];
                    double due=start+phase*spacing-lead;
                    if(i+1<n && ClockMs>due+period*.8){Skipped++;continue;}
                    bool original=phase>.99999;
                    if(mfg && !original){
                        if(cut || !midpoint)continue;
                        int index=(int)Math.Round(phase*backend)-1;
                        if(index<0 || index>=backend-1)continue;
                        while(!stop.IsCancellationRequested && ClockMs<due-.4)Thread.Sleep(1);
                        if(stop.IsCancellationRequested || Is("seeking") || Is("paused-for-cache") || Is("pause") || LocalSessionGuard.Covered)return;
                        Present(multi[index],w,h);
                        Presented(Stopwatch.GetTimestamp(),sourcePts-(1-phase)*spacing/1000,1);
                        Generated++;
                        continue;
                    }
                    bool exactMid=!cut && midpoint && Math.Abs(phase-.5)<.00001;
                    byte[] data=original?newer:exactMid?middle:synth;
                    bool held=false;
                    if(cut && !original){
                        double tick=ClockMs;
                        held=!project || !WandInterpolation.Project(history,older,synth,w,h,phase);
                        if(held)data=older;
                        cpu+=ClockMs-tick;
                    }
                    else if(!original && !exactMid){
                        double tick=ClockMs;
                        bool left=midpoint && phase<.5;
                        WandInterpolation.Render(left || !midpoint?older:middle,left?middle:newer,synth,w,h,
                            !midpoint?phase:left?2*phase:2*phase-1,settings.PredictMotion);
                        cpu+=ClockMs-tick;
                    }
                    while(!stop.IsCancellationRequested && ClockMs<due-.4)Thread.Sleep(1);
                    if(stop.IsCancellationRequested || Is("seeking") || Is("paused-for-cache") || Is("pause") || LocalSessionGuard.Covered)return;
                    Present(data,w,h);
                    Presented(Stopwatch.GetTimestamp(),sourcePts-(1-phase)*spacing/1000,
                        original?0:held?3:cut?2:1);
                    if(held)Held++;
                    else if(!original){
                        Generated++;
                        if(!exactMid)Synthesized++;
                        if(cut)Projected++;
                    }
                }
                CpuTime=(int)Math.Round(cpu);
            });
            return (int)Math.Round(spacing-lead);
        }
    }
}
