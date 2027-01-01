using System.Diagnostics;
using System.Runtime.InteropServices;
using MultiTunnelDL.Core;

internal sealed partial class TheaterPlayer
{
    private sealed partial class RtxStream
    {
        // Portable motion interpolation uses decoder pixels only. Never report
        // an NVIDIA effect or initialize a vendor worker on this path.
        private void ProcessLocal()
        {
            var data=new byte[checked(width*height*4)];
            var pin=GCHandle.Alloc(data,GCHandleType.Pinned);
            double prev=double.NaN,avg=0;
            var clock=Stopwatch.StartNew();
            int first=0,pressure=0;
            long next=0,last=0;
            bool captions=false;
            try{
                while(!stop.IsCancellationRequested){
                    long now=clock.ElapsedMilliseconds;
                    if(now>=next){
                        AiPreferences.RequireLocal();
                        RefreshGeometry();
                        if(GetValue("width")!=width || GetValue("height")!=height ||
                            Math.Abs(GetValue("container-fps")-1000/frameMs)>.25)throw new IOException("Formatwechsel");
                        captions=GetValue("sid")>0 && Is("sub-visibility");
                        DetectedHz=GetValue("display-fps");
                        if(now-last>=950){
                            FramesPerSecond=(int)Math.Round((Rendered-first)*1000d/(now-last));
                            first=Rendered;last=now;
                        }
                        next=now+350;
                    }
                    if(Is("seeking") || Is("paused-for-cache") || LocalSessionGuard.Covered || Is("eof-reached") || Is("pause")){
                        ClearOverlay();prev=double.NaN;Thread.Sleep(20);continue;
                    }
                    double pts=GetValue("time-pos"),dt=1000*(pts-prev);
                    if(Math.Abs(dt)<frameMs*.5){Thread.Sleep(1);continue;}
                    long begin=Stopwatch.GetTimestamp();
                    CapturePixels(ctx,captions?"subtitles":"video",data,out int w,out int h);
                    if(w!=width || h!=height)throw new IOException("Formatwechsel");
                    FinishRealFrame();
                    var settings=tuning;
                    double rate=WandProfiles.Rate(settings,1000/frameMs,DetectedHz);
                    OutputRate=rate;
                    direct=true;
                    int extra=ScheduleCadence(pin.AddrOfPinnedObject(),width,height,
                        Math.Abs(dt-frameMs)<frameMs*.45,false,frameMs,rate,settings,pts);
                    prev=pts;
                    LastLag=(int)Stopwatch.GetElapsedTime(begin).TotalMilliseconds+extra;
                    avg=Ready?avg*.85+LastLag*.15:LastLag;
                    Delay=(int)Math.Clamp(Math.Round(avg),0,180);
                    Ready=true;
                    pressure=Math.Max(0,pressure+(CpuTime>frameMs || dt>1.5*frameMs?2:-1));
                    if(pressure>32){Overloaded=true;throw new IOException(I18n.Get("Timeout", "fa5a417d68d3"));}
                    PathInfo=$"CPU · {width}×{height} · {1000/frameMs:0.##} → {rate:0.##} fps";
                    Status=$"{FramesPerSecond} fps · {Generated} Zwischenbilder · {CpuTime} ms · Tonkorrektur {Delay} ms";
                }
            }
            finally{pin.Free();}
        }
    }
}
