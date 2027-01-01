using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using MultiTunnelDL.Core;

internal sealed partial class TheaterPlayer
{
    [UnmanagedFunctionPointer(C)] private delegate nint Client(nint context,[MarshalAs(Utf8)]string name);
    [UnmanagedFunctionPointer(C)] private delegate int Blocking(nint context,nint args);
    private RtxStream? rtx;
    internal PlaybackAdapters.Device? PlaybackDevice {get;private set;}
    internal VideoRtx.Capabilities? RtxSupport{get;set;}
    private int correction;
    private bool dx12OutputUnavailable,d3d12DecoderUnavailable;
    internal const VideoEffect Generators=VideoEffect.DlssFg|VideoEffect.Mfg3|VideoEffect.Mfg4|VideoEffect.FsrFg|VideoEffect.XeFg;
    internal static int Factor(VideoEffect gen)=>gen switch{VideoEffect.Mfg3=>3,VideoEffect.Mfg4=>4,_=>2};
    internal const VideoEffect AllRtx=VideoEffect.Mfg3|VideoEffect.Mfg4|VideoEffect.Dlss|VideoEffect.DlssFg|VideoEffect.DlssNr;
    internal const VideoEffect Scalers=VideoEffect.Dlss|VideoEffect.Fsr|VideoEffect.XeSS|VideoEffect.Fsr4;
    internal static string ScalerName(VideoEffect effect)=>(effect&Scalers) switch{
        VideoEffect.Fsr4=>"FSR 4", VideoEffect.Fsr=>"FSR 3.1", VideoEffect.XeSS=>"XeSS", _=>"DLSS"};
    internal static bool GpuEffect(VideoEffect effect)=>(effect&(AllRtx|Scalers|Generators))!=0;
    internal bool RtxBound=>rtx!=null;
    internal bool LocalMotion=>rtx is {LocalToggle:true,Interpolate:true};
    internal bool ToggleLocalMotion()
    {
        if(rtx is not {LocalToggle:true} stream)return false;
        stream.Interpolate=!stream.Interpolate;
        return true;
    }
    internal string RtxPath=>rtx is { } stream ? stream.PathInfo+stream.Overrides : "";
    internal WandPreset SourcePreset=>RtxFormat
        ?WandProfiles.Match(live!=null && !CanSeek,Resolution.Width,Resolution.Height,SourceRate):WandPreset.None;
    internal WandPreset Preset {get;private set;}
    internal void SetPreset(WandPreset preset)
    {
        Preset=preset;
        if(rtx is {LocalToggle:true} stream)
            stream.Interpolate=preset!=WandPreset.None && DesktopAppearance.Current.RtxProfile is not (6 or 8);
        ConfigureRtx(DesktopAppearance.Current);
    }
    internal VideoTone Colors {get;private set;}=VideoTone.Default;
    internal void SetColors(VideoTone value)
    {
        Colors=value;
        if(rtx!=null)rtx.Tone=value;
    }
    internal bool CinemaDeband {get;set;}
    private DesktopAppearance EffectiveSettings(DesktopAppearance settings)
    {
        var resolved=WandProfiles.Resolve(settings,Preset);
        return CinemaDeband?resolved with{RtxDeband=true}:resolved;
    }
    internal void ConfigureRtx(DesktopAppearance settings)=>rtx?.Configure(EffectiveSettings(settings));
    private void CorrectAudio(int ms)
    {
        if(ms==correction || handle==0)return;
        var manual=AudioMs;
        Apply("audio-delay",Seconds(manual+ms));
        correction=ms;
    }
    // Switching the presenter must not restart H.264 decoding mid-GOP.
    private bool restoreDecoder;
    private void DetachRtx(bool keepDecoder=false)
    {
        if(rtx!=null && handle!=0){
            set(handle,"screenshot-sw","no");
            if(rtx.TimingAdjusted)set(handle,"video-timing-offset",rtx.PreviousTiming);
        }
        if(!keepDecoder && restoreDecoder && handle!=0){
            set(handle,"hwdec","auto-safe");
            restoreDecoder=false;
        }
        StopRenderer();
        CorrectAudio(0);
    }
    private bool RtxFormat
    {
        get
        {
            var (w,h)=Resolution;
            return w is >=160 and <=1920 && h is >=90 and <=1080 && SourceRate is >=10 and <double.PositiveInfinity &&
                Value("video-params/gamma") is not ("pq" or "hlg") && Number("video-params/rotate")==0 &&
                Math.Abs(Number("video-params/aspect")-(double)w/h)<0.005;
        }
    }
    // Independent mpv client. The UI never waits for device creation, GPU work
    // or pipe reads. Use the original video clock for all pairs including TV.
    private sealed partial class RtxStream
    {
        private readonly CancellationTokenSource stop=new();
        private readonly nint ctx;
        private readonly int width,height;
        private readonly VideoEffect mode;
        private readonly PlaybackAdapters.Device? gpu;
        private readonly bool fg;
        private readonly int backend;
        internal bool DirectDx12=>backend==7;
        private readonly string? decoderSource;
        internal bool UsingD3D12VA {get;private set;}
        private bool SwapChain=>backend is 1 or 2 or 5 or 6 or 7;
        private readonly nint displayHandle;
        private readonly bool variable;
        internal readonly bool LocalToggle;
        internal volatile bool Interpolate;
        private readonly FastVideoSurface? surface;
        internal volatile int RawTime,DrawTime;
        private volatile bool direct;
        private TaskCompletionSource<Bitmap>? snapshot;
        internal Bitmap? LiveSnapshot(){
            if(surface==null || !direct || !Ready || Failed || Is("pause") || stop.IsCancellationRequested)return null;
            var request=new TaskCompletionSource<Bitmap>(TaskCreationOptions.RunContinuationsAsynchronously);
            if(Interlocked.CompareExchange(ref snapshot,request,null)!=null)return null;
            try{
                if(!request.Task.Wait(DirectDx12?260:110) && request.TrySetCanceled())return null;
                return request.Task.GetAwaiter().GetResult();
            }finally{Interlocked.CompareExchange(ref snapshot,null,request);}
        }
        internal volatile VideoTone Tone;
        private volatile int controls;
        private volatile DesktopAppearance tuning;
        internal volatile string PathInfo="", Overrides="";
        internal void Configure(DesktopAppearance settings)=>tuning=settings;
        internal void Update(PictureLook look,bool neural,AiPreferences prefs)
            =>controls=(neural?2:0)|(prefs.VideoDenoise?4:0)|((int)look<<3)|(Math.Clamp(prefs.VideoStrength,0,100)<<8);
        private readonly double frameMs;
        private readonly Get read=Fn<Get>("get_property");
        private readonly Blocking command=Fn<Blocking>("command");
        private readonly string id;
        private static int next;
        internal volatile int Rendered,Generated,Delay;
        internal volatile int ProcessedCount,Midpoints,LastFilters;
        internal long WorkerTicks;
        internal volatile int FramesPerSecond;
        internal volatile int SourceWait,WorkerWait,LastLag;
        internal volatile bool Failed,Ready,Overloaded;
        internal volatile string Failure="";
        internal volatile string Status="Playback is prepared";
        internal readonly bool TimingAdjusted;
        internal readonly string PreviousTiming;
        internal RtxStream(TheaterPlayer p,VideoEffect mode)
        {
            this.mode=mode;
            gpu=p.PlaybackDevice;
            Tone=p.Colors;
            tuning=p.EffectiveSettings(DesktopAppearance.Current);
            backend=(mode&Generators) switch{
                VideoEffect.FsrFg=>1,VideoEffect.XeFg=>2,VideoEffect.Mfg3=>p.RtxSupport?.Stream3==true?5:3,VideoEffect.Mfg4=>p.RtxSupport?.Stream4==true?6:4,_=>0};
            double sourceRate=p.SourceRate;
            double targetRate=WandProfiles.Rate(tuning,sourceRate,p.DisplayRate);
            if(mode.HasFlag(VideoEffect.DlssFg) && !p.dx12OutputUnavailable &&
                Math.Abs(targetRate-2*sourceRate)<.15 &&
                Control.FromHandle(p.videoParent) is {InvokeRequired:false})backend=7;
            if(backend==7 && !p.d3d12DecoderUnavailable && !p.second && p.file is {} local &&
                Path.GetExtension(local).ToLowerInvariant() is ".mov" or ".mp4" &&
                (mode&(VideoEffect.Dlss|VideoEffect.XeSS))!=0 && p.Number("vid")==1 &&
                (p.Number("sid")<=0 || !p.Flag("sub-visibility")))
                decoderSource=local;
            fg=backend is 3 or 4 || mode.HasFlag(VideoEffect.DlssFg);
            LocalToggle=backend==0 && (mode&Scalers)!=0 && p.RtxSupport is {Fg:false};
            Interpolate=backend!=0 || fg || mode==VideoEffect.LocalFrames || (p.Preset!=WandPreset.None && tuning.RtxProfile is not (6 or 8));
            // Keep a single surface for a scaler without hardware FG. Toggling
            // its local cadence leaves the GPU context and color state intact.
            variable=Interpolate || LocalToggle;
            (width,height)=p.Resolution;
            frameMs=1000/p.SourceRate;
            id=(Interlocked.Increment(ref next)%48+1).ToString(CultureInfo.InvariantCulture);
            ctx=Fn<Client>("create_client")(p.handle,"mtdl-graphics-"+id);
            if(ctx==0)throw new IOException();
            // Keep the decoded image available to screenshot-raw independently
            // of the swap chain. Revert to the normal decoder when leaving RTX.
            if(variable && Control.FromHandle(p.videoParent) is {} host && !host.InvokeRequired)
                surface=new FastVideoSurface(host);
            if(SwapChain)displayHandle=surface?.Handle??0;
            PreviousTiming=p.Value("video-timing-offset");
            if(PreviousTiming.Length==0)PreviousTiming=p.Value("options/video-timing-offset");
            TimingAdjusted=surface!=null && PreviousTiming.Length>0 && p.set(p.handle,"video-timing-offset","0.002")==0;
            p.set(p.handle,"screenshot-sw","yes");
            if(!p.restoreDecoder && p.Value("hwdec-current")=="d3d11va")
                p.restoreDecoder=p.set(p.handle,"hwdec",TimingAdjusted?"no":"d3d11va-copy")==0;
            Completion=Task.Factory.StartNew(ProcessFrames,CancellationToken.None,TaskCreationOptions.LongRunning,TaskScheduler.Default);
        }
        internal Task Completion {get;}
        internal void Stop(){
            stop.Cancel();
            surface?.Dispose();
        }
        private double GetValue(string name)=>read(ctx,name,5,out long b)>=0 && double.IsFinite(BitConverter.Int64BitsToDouble(b))?
            BitConverter.Int64BitsToDouble(b):0;
        private bool Is(string name)=>read(ctx,name,3,out long b)>=0 && (int)b!=0;
        private void Execute(params string[] values)
        {
            nint[] args=new nint[values.Length+1];
            var block=Marshal.AllocHGlobal(IntPtr.Size*args.Length);
            try
            {
                for(int i=0;i<values.Length;i++)args[i]=Marshal.StringToCoTaskMemUTF8(values[i]);
                Marshal.Copy(args,0,block,args.Length);
                if(command(ctx,block)<0)throw new IOException(I18n.Get("Overlay not available.", "ef508276aa67"));
            }
            finally
            {
                Marshal.FreeHGlobal(block);
                foreach(var a in args)if(a!=0)Marshal.FreeCoTaskMem(a);
            }
        }
        private bool visible;
        private Task? pending;
        private void FinishRealFrame()
        {
            var work=pending;pending=null;
            work?.GetAwaiter().GetResult();
        }
        internal Action<double,int,nint,int,int>? ObserveFramePixels {get;set;}
        private void ScheduleRealFrame(byte[] data,int w,int h,double interval,double pts)
        {
            var start=Stopwatch.GetTimestamp();
            pending=Task.Run(()=>{
                while(Stopwatch.GetElapsedTime(start).TotalMilliseconds<interval/2-0.5 && !stop.IsCancellationRequested)
                    Thread.Sleep(1);
                if(!stop.IsCancellationRequested && !Is("seeking") && !Is("paused-for-cache"))
                {
                    int before=Rendered;
                    Present(data,w,h);
                    if(Rendered!=before)Presented(Stopwatch.GetTimestamp(),pts,0);
                }
            });
        }
        private void ClearOverlay()
        {
            FinishRealFrame();
            ResetCadence();
            if(surface!=null && !stop.IsCancellationRequested)surface.HideFrame();
            if(visible){Execute("overlay-remove",id);visible=false;}
        }
        private void Present(byte[] data,int w,int h)
        {
            if(data.Length<w*h*4)throw new InvalidDataException();
            var pin=GCHandle.Alloc(data,GCHandleType.Pinned);
            try{PresentPixels(pin.AddrOfPinnedObject(),w,h);}
            finally{pin.Free();}
        }
        private volatile string[]? geometry;
        private void RefreshGeometry()
        {
            int left=(int)GetValue("osd-dimensions/ml"),top=(int)GetValue("osd-dimensions/mt");
            int dw=(int)(GetValue("osd-width")-left-GetValue("osd-dimensions/mr"));
            int dh=(int)(GetValue("osd-height")-top-GetValue("osd-dimensions/mb"));
            if(dw>0 && dh>0 && dw<=16384 && dh<=16384)
                geometry=[N(left),N(top),N(dw),N(dh)];
        }
        private static string N(long v)=>v.ToString(CultureInfo.InvariantCulture);
        private void PresentPixels(nint pixels,int w,int h)
        {
            if(geometry is not {} g || pixels==0)return;
            if(stop.IsCancellationRequested || LocalSessionGuard.Covered)return;
            if(surface!=null && direct){
                if(visible){Execute("overlay-remove",id);visible=false;}
                long tick=Stopwatch.GetTimestamp();
                if(!surface.DrawFrame(pixels,w,h,new Rectangle(int.Parse(g[0]),int.Parse(g[1]),int.Parse(g[2]),int.Parse(g[3])))){
                    if(stop.IsCancellationRequested)return;
                    throw new IOException("Videoausgabe");
                }
                DrawTime=(int)Stopwatch.GetElapsedTime(tick).TotalMilliseconds;
                if(Interlocked.Exchange(ref snapshot,null) is {} request){
                    using var source=new Bitmap(w,h,w*4,System.Drawing.Imaging.PixelFormat.Format32bppRgb,pixels);
                    var saved=(Bitmap)source.Clone();
                    if(!request.TrySetResult(saved))saved.Dispose();
                }
                Rendered++;return;
            }
            surface?.HideFrame();
            // Synchronous command only. mpv copies the bitmap before returning.
            Execute("overlay-add",id,g[0],g[1],"&"+N(pixels.ToInt64()),"0","bgra",N(w),N(h),N(w*4),g[2],g[3]);
            visible=true;Rendered++;
        }
        // One decoded frame at most. The worker owns the shared copy until
        // it replies, so the CPU buffer is free for mpv during the GPU pass.
        private (double Time,long Tick) CaptureNext(double last,byte[] data,bool subtitles,double interval,nint destination,int capacity)
        {
            long start=Stopwatch.GetTimestamp();
            while(!stop.IsCancellationRequested && Stopwatch.GetElapsedTime(start).TotalMilliseconds<interval+frameMs*.5)
            {
                if(Is("seeking") || Is("pause") || Is("paused-for-cache") || Is("eof-reached") || LocalSessionGuard.Covered)break;
                double time=GetValue("time-pos");
                if((time-last)*1000>=interval-frameMs*.40)
                {
                    long tick=Stopwatch.GetTimestamp();
                    CapturePixels(ctx,subtitles?"subtitles":"video",data,out int w,out int h,destination,capacity);
                    if(w!=width || h!=height)throw new IOException("Formatwechsel");
                    RawTime=(int)Stopwatch.GetElapsedTime(tick).TotalMilliseconds;
                    return (time,tick);
                }
                Thread.Sleep(2);
            }
            return default;
        }
        private void ProcessFrames()
        {
            var token=stop.Token;
            Task<(double Time,long Tick)>? ahead=null;
            Task? clockSampler=null;
            try
            {
                if(mode==VideoEffect.LocalFrames){ProcessLocal();return;}
                int vendor=mode.HasFlag(VideoEffect.Fsr4)?7:mode.HasFlag(VideoEffect.Fsr)?5:mode.HasFlag(VideoEffect.XeSS)?6:0;
                using var worker=new VideoRtx(token,"stack",mode.HasFlag(VideoEffect.DlssNr),vendor,gpu,(mode&((backend is 5 or 6)?VideoEffect.Dlss:AllRtx))!=0,backend,decoderSource);
                UsingD3D12VA=worker.HardwareDecode;
                var input=new BinaryWriter(worker.Writer);
                var output=new BinaryReader(worker.Reader);
                int scale=(mode&Scalers)!=0?2:1;
                int capacity=checked(Math.Min(1920,width*scale)*Math.Min(1080,height*scale)*4);
                input.Write(width);input.Write(height);input.Write(Math.Max(1,(int)Math.Round(frameMs)));
                input.Write((backend<<16)|(int)(mode&VideoEffect.DlssNr)|(fg?32:0)|(scale==2?16:0));
                if(SwapChain){
                    if(displayHandle==0)throw new IOException(I18n.Get("Video window missing", "3bcc1a4f76c9"));
                    input.Write((long)displayHandle);
                }
                int total=checked(capacity*(backend is 3 or 4?backend:fg?2:1));
                using var shared=worker.Share(total,input);
                if(shared.PointerOffset!=0 || shared.Capacity!=total)throw new InvalidDataException();
                var pixels=shared.SafeMemoryMappedViewHandle.DangerousGetHandle();
                if(UsingD3D12VA)worker.SendMediaHandle(input);
                input.Flush();
                if(output.ReadUInt32()!=0x4f58474e)throw new InvalidDataException();
                using var decoderTimer=UsingD3D12VA?new DecoderFrameTimer():null;
                DecoderCadence? decoderCadence=null;
                if(UsingD3D12VA){
                    decoderCadence=new();
                    clockSampler=Task.Factory.StartNew(SampleDecoderClock,CancellationToken.None,
                        TaskCreationOptions.LongRunning,TaskScheduler.Default);
                }
                Status=fg?I18n.Get("Waiting for a pair of pictures", "267c76b6163a"):I18n.Get("Waiting for video image", "b9f5d7121291");
                var source=DirectDx12?[]:new byte[width*height*4];
                int inputSlot=0;
                var spare=fg && !DirectDx12?new byte[capacity]:[];
                VideoTone? priorTone=null;
                int late=0,processed=0,lastControls=-1,lastSize=0;
                double previous=double.NaN,avg=0,previousPresentedPts=double.NaN;
                var watch=Stopwatch.StartNew();
                long pollAt=0,rateAt=0;
                int startCount=0;
                bool captions=false;
                DesktopAppearance? applied=null;
                int settling=0;
                var qualityControl=new WandQuality();
                bool traceFrames=Environment.GetEnvironmentVariable("MTDL_XESS_TRACE")=="1";
                long lastTraceSubmit=0;
                long lastLoopTick=0;
                double previousGcPause=0, worstLoop=0, worstSleep=0, previousTail=0;
                double sleepStarted=0;
                int blockedLoops=0;
                double hz=UsingD3D12VA?0:GetValue("display-fps"),lastRate=0;
                int stride=1,lastStride=0,stalls=0,slack=0;
                double cost=0;
                while(!token.IsCancellationRequested)
                {
                    if(traceFrames){
                        long now=Stopwatch.GetTimestamp();
                        if(lastLoopTick!=0)worstLoop=Math.Max(worstLoop,Stopwatch.GetElapsedTime(lastLoopTick,now).TotalMilliseconds);
                        lastLoopTick=now;
                        if(sleepStarted!=0){
                            worstSleep=Math.Max(worstSleep,watch.Elapsed.TotalMilliseconds-sleepStarted);
                            sleepStarted=0;
                        }
                    }
                    worker.Arm();
                    if(decoderClockFailure is {} clockFailure)throw new IOException(clockFailure);
                    var clock=Volatile.Read(ref decoderClockSample);
                    if(UsingD3D12VA && (clock==null || geometry==null)){Thread.Sleep(3);continue;}
                    bool paused=clock?.Paused??Is("pause");
                    if(watch.ElapsedMilliseconds>=pollAt)
                    {
                        if(!UsingD3D12VA)AiPreferences.RequireLocal();
                        long now=watch.ElapsedMilliseconds;
                        if(now-rateAt>=950){
                            FramesPerSecond=(int)Math.Round((Rendered-startCount)*1000d/(now-rateAt));
                            startCount=Rendered;rateAt=now;
                        }
                        if(!UsingD3D12VA){
                            if(GetValue("width")!=width || GetValue("height")!=height ||
                               Math.Abs(GetValue("container-fps")-1000/frameMs)>.25)throw new IOException("Formatwechsel");
                            RefreshGeometry();
                            captions=GetValue("sid")>0 && Is("sub-visibility");
                        }
                        double updated=UsingD3D12VA?Volatile.Read(ref decoderDisplayHz):GetValue("display-fps");
                        if(updated is >=20 and <=1000)hz=updated;
                        DetectedHz=hz;
                        pollAt=watch.ElapsedMilliseconds+350;
                    }
                    var captured=ahead?.GetAwaiter().GetResult()??default;
                    ahead=null;
                    token.ThrowIfCancellationRequested();
                    bool blocked=clock!=null?clock.Blocked || Stopwatch.GetElapsedTime(clock.Timestamp).TotalMilliseconds>180:
                        Is("seeking") || Is("paused-for-cache") || Is("eof-reached");
                    if(blocked || LocalSessionGuard.Covered)
                    {
                        if(traceFrames)blockedLoops++;
                        Status="Wiedergabepause";ClearOverlay();previous=double.NaN;decoderCadence?.Reset();Thread.Sleep(14);continue;
                    }
                    double position;
                    if(decoderCadence!=null && clock!=null){
                        if(!decoderCadence.Select(clock,stride*frameMs/1000,previous,Delay,out position,out bool reset)){
                            if(traceFrames)sleepStarted=watch.Elapsed.TotalMilliseconds;
                            decoderTimer!.Wait(decoderCadence.Deadline);continue;
                        }
                        if(reset)previous=double.NaN;
                    }else position=GetValue("time-pos");
                    // A 35 ms capture used to be thrown out and repeated at 50 Hz
                    // (old tolerance 29 ms), doubling the delay. Consume the one
                    // prefetched image while it still fits the audio compensation.
                    double age=(position-captured.Time)*1000;
                    bool buffered=captured.Tick!=0 && !paused && age>=-frameMs*.4 &&
                        age<Math.Max(frameMs*1.45,80) && Stopwatch.GetElapsedTime(captured.Tick).TotalMilliseconds<90;
                    var pts=buffered?captured.Time:position;
                    double diff=(pts-previous)*1000;
                    var settings=tuning;
                    bool auto=settings.RtxProfile!=1;
                    int target=Math.Clamp(settings.RtxBudget,20,160);
                    // Choose the final canvas first. DLSS reconstructs into it;
                    // never double a full size decoder frame to downsample it later.
                    int goal=settings.RtxOutput switch{1=>720,2=>1080,_=>height};
                    int maxHeight=Math.Min(1080,Math.Min(height*scale,1920*height/width));
                    if(scale==2 && mode.HasFlag(VideoEffect.DlssNr))goal=Math.Max(720,goal);
                    int high=Math.Min(maxHeight,goal);
                    if(DirectDx12 && Math.Abs(WandProfiles.Rate(settings,1000/frameMs,hz)-2000/frameMs)>=.15)
                        throw new IOException(I18n.Get("Frame rate does not match DX12 output", "69bedb2d2827"));
                    bool streamFilm=backend is 5 or 6 && frameMs>=33 && scale==2 && mode.HasFlag(VideoEffect.DlssNr);
                    // Prefer a cheaper reconstruction over sacrificing film frames. A manual
                    // stride stays explicit, including on a 3x/4x swap chain.
                    bool adaptiveStride=auto && settings.WandReduce && settings.RtxStride==0
                        && (!streamFilm || qualityControl.Level>=3);
                    if(settings!=applied){
                        stride=adaptiveStride?1:Math.Clamp(settings.RtxStride,1,3);
                        stalls=slack=late=0;
                        applied=settings;
                        qualityControl.Reset(settings.DlssQuality && !(streamFilm && auto && backend==6 && vendor==0 && settings.WandReduce));
                    }
                    int step=stride;
                    double interval=frameMs*step;
                    double rate=backend!=0?Factor(mode&Generators)*1000/interval:Interpolate?WandProfiles.Rate(settings,1000/interval,hz):1000/interval;
                    bool variableRate=!SwapChain && variable && rate>1000/interval+.001 && (!fg || Math.Abs(rate-2000/interval)>.001);
                    bool doubleRate=fg && !variableRate && rate>1000/interval+.001;
                    OutputRate=rate;
                    int showH=high;
                    bool quality=scale==2 && qualityControl.Level==0;
                    int rh=scale==1?showH:Math.Min(height,Math.Max(90,quality?(2*showH+2)/3:(showH+1)/2));
                    int WidthFor(int h)=>h==height?width:Math.Clamp((width*h/height+1)&~1,160,1920);
                    int rw=Math.Min(width,WidthFor(rh));
                    int showW=scale==1?rw:Math.Clamp(WidthFor(showH),rw,Math.Min(1920,rw*2));
                    int length=checked(showW*showH*4);
                    int nr=Math.Clamp(settings.NrQuality+Math.Max(0,qualityControl.Level-1),0,3);
                    int fx=controls|(settings.RtxDeband?1<<29:0)|(Math.Clamp(settings.RtxDenoise,0,2)<<6)|(settings.PredictMotion?32768:0)|(rh<<16)|(nr<<27);
                    int srModel=vendor!=0?vendor:scale==2?Math.Clamp(settings.RtxSrModel,0,4):0;
                    int network=mode.HasFlag(VideoEffect.DlssNr)?Math.Clamp(settings.RtxNrModel,0,2):0;
                    if(streamFilm && auto && network==0)network=2;
                    // 0..10 width, 11..13 SR, 14..15 NR, 16..26 height, 27..28 stride, 29 FG Lite.
                    int size=showW|(showH<<16)|(srModel<<11)|(network<<14)|(fg && settings.RtxFgLite?1<<29:0);
                    bool rebuild=((fx^lastControls)&0x1fff0000)!=0 || size!=lastSize;
                    if(rebuild || step!=lastStride || Math.Abs(lastRate-rate)>.001){
                        lastRate=rate;
                        settling=processed==0?6:12;cost=0;late=0;
                        var work=$"{rw}×{rh}";
                        var outputSize=$"{showW}×{showH}";
                        PathInfo=$"Source {width}×{height} · {1000/frameMs:0.#} fps"+(step==1?"":$" Each {step}Picture")+
                            (mode.HasFlag(VideoEffect.DlssNr)?$" → NR {work} ({new[]{"100","67","58","50"}[nr]} %)":"")+
                            (scale==2?$" → {ScalerName(mode)} {work} auf {outputSize}":"")+
                            (backend!=0?$" → {EffectName(mode&Generators)} · Objective {rate:0.##} fps"+(DirectDx12?" · DX12-Direktausgabe":""):doubleRate || variableRate?$" → {(fg?"FG":I18n.Get("Local intermediate images", "f28c40d92a32"))} {outputSize} bis {rate:0.##} fps"+(variableRate?(" " + I18n.Get("· variable", "ea03bf6f00d8")):""):"")+
                            $" {I18n.Get("→ Issued", "e317abe734ea")} {outputSize}";
                    }
                    var grade=Tone;
                    bool gradeChange=grade!=priorTone;
                    bool changed=fx!=lastControls || size!=lastSize || step!=lastStride;
                    bool captureOutput=DirectDx12 && Volatile.Read(ref snapshot)!=null;
                    if(!captureOutput && !changed && !(gradeChange && paused) && (Math.Abs(diff)<frameMs*.51 || diff>0 && diff<interval-frameMs*.40 && !paused)){Thread.Sleep(paused?36:2);continue;}
                    // Recover from a one-frame scheduling slip with the measured
                    // spacing. Never interpolate across a seek or a long pause.
                    int span=double.IsFinite(diff)?(int)Math.Round(diff/frameMs):0;
                    bool pair=!changed && !paused && span>=step && span<=Math.Min(3,step+1)
                        && Math.Abs(diff-span*frameMs)<frameMs*.45 && (span==step || diff<=85);
                    double spacing=pair?span*frameMs:interval;
                    long begin=buffered?captured.Tick:Stopwatch.GetTimestamp();
                    nint framePixels=DirectDx12?pixels+inputSlot*capacity:pixels;
                    int w=width,h=height;
                    if(!UsingD3D12VA && !buffered){
                        if(processed==0)Status="Read video picture";
                        CapturePixels(ctx,captions?"subtitles":"video",source,out w,out h,DirectDx12?framePixels:0,capacity);
                        if(w!=width || h!=height)throw new IOException();
                    }
                    previous=pts;
                    if(processed==0)Status="Image on graphics card";
                    if(!DirectDx12)Marshal.Copy(source,0,pixels,source.Length);
                    lastControls=fx;lastSize=size;lastStride=step;
                    worker.Arm(rebuild || processed==0?26000:3000);
                    priorTone=grade;
                    input.Write(fx|(pair?1:0)|(1<<30)|(captureOutput?1<<31:0));
                    input.Write(size|(((pair?span:step)-1)<<27));
                    input.Write(grade.Gains);input.Write(grade.Levels);input.Write(grade.Sharpness);
                    if(DirectDx12)input.Write(inputSlot);
                    if(UsingD3D12VA){input.Write(pts);input.Write((float)interval);}
                    input.Flush();
                    if(processed==0)Status="Waiting for a graphics card";
                    long submitted=Stopwatch.GetTimestamp();
                    if(!UsingD3D12VA && variable && !rebuild && (mode.HasFlag(VideoEffect.DlssNr) || width>=960) && processed>0 && !Is("pause")){
                        bool subtitles=captions;
                        nint prefetchTarget=DirectDx12?pixels+(1-inputSlot)*capacity:0;
                        ahead=Task.Run(()=>CaptureNext(pts,source,subtitles,interval,prefetchTarget,capacity));
                    }
                    if(DirectDx12)inputSlot=1-inputSlot;
                    int bytes;
                    long nativePrevious=0,nativeMid=0,nativeOriginal=0;
                    try{
                        bytes=output.ReadInt32();
                        if(DirectDx12){
                            nativePrevious=output.ReadInt64();
                            nativeMid=output.ReadInt64();
                            nativeOriginal=output.ReadInt64();
                            if(rebuild)previousPresentedPts=double.NaN;
                            if(captureOutput && Interlocked.Exchange(ref snapshot,null) is {} pendingSnapshot){
                                // A GDI+ clone may retain the shared frame buffer.
                                // Detach the image before the worker accepts new pixels.
                                var snapshotPixels=new byte[length];
                                Marshal.Copy(framePixels,snapshotPixels,0,length);
                                var format=System.Drawing.Imaging.PixelFormat.Format32bppRgb;
                                var result=new Bitmap(showW,showH,format);
                                try{
                                    var bits=result.LockBits(new Rectangle(0,0,showW,showH),
                                        System.Drawing.Imaging.ImageLockMode.WriteOnly,format);
                                    try{
                                        for(int y=0;y<showH;y++)Marshal.Copy(snapshotPixels,y*showW*4,bits.Scan0+y*bits.Stride,showW*4);
                                    }finally{result.UnlockBits(bits);}
                                    if(!pendingSnapshot.TrySetResult(result))result.Dispose();
                                }catch{result.Dispose();pendingSnapshot.TrySetCanceled();throw;}
                            }
                        }
                    }
                    catch(EndOfStreamException){Failure=worker.Diagnostic;throw;}
                    Overrides=((backend is 5 or 6)?" · Streamline MFG · Community":"")+(vendor==0?worker.SrOverride:"")+worker.FgOverride+(worker.NrShared?(" " + I18n.Get("· NR-GPU texture", "a2715fb7540a")):"")+(worker.DecoderConfirmed?(" " + I18n.Get("· D3D12VA · GPU motion data", "69c5bb6f4161")):"");
                    long workerTicks=Stopwatch.GetTimestamp()-submitted;
                    WorkerWait=(int)(workerTicks*1000d/Stopwatch.Frequency);
                    if(traceFrames && pts is (>=78 and <81) or (>=90 and <94) or (>=118 and <121)){
                        double submissionGap=lastTraceSubmit==0?0:Stopwatch.GetElapsedTime(lastTraceSubmit,submitted).TotalMilliseconds;
                        lastTraceSubmit=submitted;
                        double gcPause=GC.GetTotalPauseDuration().TotalMilliseconds;
                        Console.Error.WriteLine($"hosttrace {pts:F4} submit={submissionGap:F2} diff={diff:F2} worker={WorkerWait} loop={worstLoop:F2} sleep={worstSleep:F2} gc={gcPause-previousGcPause:F2} tail={previousTail:F2} prep={Stopwatch.GetElapsedTime(lastLoopTick,submitted).TotalMilliseconds:F2} blocked={blockedLoops} stride={step} rebuild={rebuild} level={qualityControl.Level}");
                        previousGcPause=gcPause;
                        worstLoop=worstSleep=0;
                        blockedLoops=0;
                    }
                    SourceWait=(int)Stopwatch.GetElapsedTime(begin,submitted).TotalMilliseconds;
                    bool midpoint=SwapChain?bytes==Factor(mode&Generators)*length:fg && pair && bytes==(backend>=3?backend:2)*length;
                    if(!midpoint && bytes!=length)throw new InvalidDataException();
                    token.ThrowIfCancellationRequested();
                    bool interrupted=UsingD3D12VA?Volatile.Read(ref decoderClockSample)?.Blocked==true:Is("seeking");
                    if(interrupted || LocalSessionGuard.Covered){ClearOverlay();previous=double.NaN;decoderCadence?.Reset();continue;}
                    var elapsed=Stopwatch.GetElapsedTime(begin).TotalMilliseconds;
                    // An occasional late frame is harmless. Repeated misses
                    // release the worker instead of letting playback drift.
                    double renderTime=WorkerWait;
                    // A buffered frame includes the wait for its predecessor.
                    // Apply the load limit to actual GPU work, and bound total
                    // video lag to the available audio correction separately.
                    double deadline=Math.Max(100,Math.Min(180,target+40))-(variableRate?spacing*.85:fg?spacing*.5:0);
                    bool running=UsingD3D12VA?Volatile.Read(ref decoderClockSample)?.Paused==false:!Is("pause");
                    bool discard=elapsed>deadline && running;
                    bool missed=renderTime>interval*1.12 || !pair || discard;
                    // No growing queue. Advance from the media clock; an intentional
                    // two-frame gap is an adjacent pair in the reduced cadence.
                    if(adaptiveStride && running && !changed && settling<=0){
                        bool behind=discard || diff>interval+frameMs*.45 || renderTime>interval*1.05;
                        stalls=Math.Clamp(stalls+(behind?2:-1),0,16);
                        slack=pair && !discard && renderTime<interval*.52 && elapsed<interval*.75?slack+1:0;
                        if(stalls>=12 && stride<3 && frameMs*(stride+1)<=90){
                            stride++;stalls=slack=0;
                        }else if(slack>=150 && stride>1){
                            stride--;slack=stalls=0;
                        }
                    }
                    if(discard)Status=$"{I18n.Get("Image delayed ·", "5f8c4f5be6f6")} {elapsed:0} {I18n.Get("ms · GPU waiting time", "8bc25bf5954f")} {renderTime:0} ms";
                    if(!changed && running){
                        cost=cost==0?renderTime:cost*.84+renderTime*.16;
                        if(settling>0)settling--;
                        else if(auto && (scale==2 || mode.HasFlag(VideoEffect.DlssNr))){
                            // Judge GPU headroom by throughput. A 24p film has
                            // 41.7 ms of processing budget even at 72 fps out.
                            double load=Math.Max(cost,CpuTime+DrawTime*rate*interval/1000d)/interval;
                            bool overloaded=discard || renderTime>interval*1.10 || diff>interval*1.5 ||
                                elapsed>target+interval*.4;
                            bool allowUpgrade=settings.WandHeadroom && settings.RtxProfile!=8 &&
                                !(streamFilm && backend==6 && vendor==0 && qualityControl.Level==1 && settings.WandReduce);
                            qualityControl.Observe(load,overloaded,allowUpgrade,settings.WandReduce);
                        }
                    }
                    if(processed>2 && !changed && running && missed && settling<=0)
                    {
                        if(++late>(streamFilm && auto && settings.WandReduce && qualityControl.Level<3?32:14) && (discard || renderTime>interval*1.75 || diff>Math.Max(110,interval*2.5))){
                            Overloaded=true;
                            throw new IOException(I18n.Get("Timeout", "fa5a417d68d3"));
                        }
                    }
                    else late=Math.Max(0,late-1);
                    if(discard && !DirectDx12){
                        ClearOverlay();processed++;previous=double.NaN;
                        if(ahead!=null){ahead.GetAwaiter().GetResult();ahead=null;}
                        continue;
                    }
                    LastFilters=fx;
                    Interlocked.Add(ref WorkerTicks,workerTicks);
                    ProcessedCount++;
                    if(midpoint)Midpoints++;
                    if(Rendered==0)Status="Prepare for the display";
                    FinishRealFrame();
                    direct=running;
                    int extra=0;
                    if(SwapChain){
                        ResetCadence();
                        if(geometry is {} rect && surface!=null){
                            // A swap-chain completion acknowledges a whole batch, not individual scan-outs.
                            if(DirectDx12){
                                if(nativePrevious!=0 && double.IsFinite(previousPresentedPts))
                                    Presented(nativePrevious,previousPresentedPts,0);
                                if(nativeMid!=0)Presented(nativeMid,pts-spacing/2000,midpoint?1:3);
                                if(nativeOriginal!=0)Presented(nativeOriginal,pts,0);
                                previousPresentedPts=nativeMid!=0?pts:double.NaN;
                            }else Presented(Stopwatch.GetTimestamp(),pts,0);
                            surface.ShowNative(new Rectangle(int.Parse(rect[0]),int.Parse(rect[1]),int.Parse(rect[2]),int.Parse(rect[3])));
                            Rendered++;
                            if(midpoint){int added=bytes/length-1;Generated+=added;Rendered+=added;}
                            else if(DirectDx12 && nativeMid!=0){Held++;Rendered++;}
                            extra=running && (!DirectDx12 || nativeMid!=0)?(int)Math.Round(interval*(1-1d/Factor(mode&Generators))):0;
                        }
                    }
                    else if(variableRate && running){
                        extra=ScheduleCadence(pixels,showW,showH,pair && span==step,midpoint,interval,rate,settings,pts);
                    }
                    else if(midpoint && doubleRate)
                    {
                        ResetCadence();
                        extra=(int)Math.Round(spacing*.5);
                        // mpv copies the bitmap during overlay-add. Keep one independent
                        // full-resolution frame while the next source reuses the mapping.
                        Marshal.Copy(pixels,spare,0,length);
                        PresentPixels(pixels+length,showW,showH);
                        Presented(Stopwatch.GetTimestamp(),pts-spacing/2000,1);
                        ObserveFramePixels?.Invoke(pts,1,pixels+length,showW,showH);
                        ObserveFramePixels?.Invoke(pts,0,pixels,showW,showH);
                        Generated++;
                        ScheduleRealFrame(spare,showW,showH,spacing,pts);
                    }
                    else {
                        ResetCadence();
                        int before=Rendered;
                        PresentPixels(pixels,showW,showH);
                        if(Rendered!=before)Presented(Stopwatch.GetTimestamp(),pts,0);
                    }
                    // A cold model load is not a steady-state audio delay.
                    LastLag=(int)Stopwatch.GetElapsedTime(begin).TotalMilliseconds+extra;
                    Ready=true;
                    avg=processed++<2?Math.Min(LastLag,frameMs):avg*.85+LastLag*.15;
                    Delay=(int)Math.Clamp(Math.Round(avg),0,180);
                    Status=$"{(scale==2?quality?(I18n.Get("Quality ·", "83d852430a8c") + " "):(I18n.Get("Performance ·", "df207758d296") + " "):"")}{rw}×{rh} → {showW}×{showH} · {FramesPerSecond} fps"+(step>1?$" · Each {step}Picture":"")+(variable?$" · {Generated} Intermediate images · Target {rate:0.##} fps":"")+$" · {Delay} ms · GPU waiting time {cost:0.#} ms"+(auto?$" / Objective {target} ms":"")+
                        (variableRate?$" · Local {CpuTime} ms · sections {SceneCuts} · rejected {Skipped}":"");
                    if(traceFrames)previousTail=Stopwatch.GetElapsedTime(submitted).TotalMilliseconds-WorkerWait;
                }
            }
            catch(Exception e) when(e is not OutOfMemoryException)
            {
                if(Failure=="")Failure=e.GetType().Name+(e is IOException && e.Message=="Timeout"?" deadline":"");
                Status=Overloaded?I18n.Get("Graphic load too high", "7992f97f5561"):I18n.Get("GPU processing interrupted", "91ea9e440054");
                Failed=!token.IsCancellationRequested;
            }
            finally
            {
                stop.Cancel();
                try{ahead?.GetAwaiter().GetResult();}catch(Exception e) when(e is not OutOfMemoryException){}
                try{clockSampler?.GetAwaiter().GetResult();}catch(Exception e) when(e is not OutOfMemoryException){}
                try{ClearOverlay();}catch(Exception e) when(e is not OutOfMemoryException){}
                Fn<Destroy>("destroy")(ctx);
            }
        }
    }
}
