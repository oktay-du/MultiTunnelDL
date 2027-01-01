// Run via dotnet exec beside the player, with an isolated MULTITUNNELDL_DATA.
// Optional args: local MPEG-TS fixture (1920x1080 @ 50), local 24 fps film.
using System;
using System.IO;
using System.Linq;
using System.Diagnostics;
using System.Collections.Generic;
using System.Reflection;
using System.Drawing;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using MultiTunnelDL.Core;

static class WandProfilesOffline
{
    const BindingFlags All=BindingFlags.Static|BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic;
    static readonly Assembly app=Assembly.LoadFile(Path.Combine(Environment.GetEnvironmentVariable("MTDL_TEST_BUILD"),Environment.GetEnvironmentVariable("MTDL_TEST_DESKTOP_DLL")??"MultiTunnelDL.dll"));
    static Type T(string name)=>app.GetType(name,true);
    static object Call(object obj,string name,params object[] args)=>(obj as Type??obj.GetType()).GetMethod(name,All).Invoke(obj is Type?null:obj,args);
    static object Read(object obj,string name)=>(obj as Type??obj.GetType()).GetProperty(name,All).GetValue(obj is Type?null:obj);
    static object Field(object obj,string name)=>obj.GetType().GetField(name,All).GetValue(obj);
    static void Check(bool ok,string name){if(!ok)throw new Exception(name);Console.WriteLine("PASS "+name);}
    static void Cases()
    {
        object Tone(params int[] args)=>Call(T("VideoTone"),"From",(object)args);
        var neutral=Tone(0,0,0,0,0,0,0,0,0);
        Check((uint)Read(neutral,"Gains")==0x64646464 && (uint)Read(neutral,"Levels")==0x64646464 &&
            (string)Call(neutral,"Shader","")=="","original color packet and shader");
        var colors=Tone(-100,100,-90,10,101,-200,30,22,222);
        Check((uint)Read(colors,"Gains")==0x6E0AC800 && (uint)Read(colors,"Levels")==0x7A8200C8 &&
            (int)Read(colors,"Sharpness")==100,"gain and tone channels bounded");
        Check(((string)Call(colors,"Shader","")).Contains("MTDL color"),"mpv custom shader");
        var profiles=T("WandProfiles");
        object Match(bool live,double fps,int w=1920,int h=1080)=>Call(profiles,"Match",live,w,h,fps);
        var tv=Match(true,50);var film=Match(false,24);
        Check(tv.ToString()=="Live50" && film.ToString()=="Cinema24","1080p50 vs 24");
        Check(Match(false,24000.0/1001).Equals(film),"23.976");
        Check(Match(false,50).ToString()=="Video" && Match(true,50,1280,720).ToString()=="Video","non-TV and 720p");
        foreach(double rate in new[]{0,-1,9,121,double.NaN})
            Check(Match(true,rate).ToString()=="None","unchanged "+rate);
        object Pick(bool x,bool f,bool d,bool g,bool n){
            var caps=Activator.CreateInstance(T("VideoRtx+Capabilities"),All,null,new object[]{d,g,"local",n,f,x},null);
            return Call(profiles,"Select",tv,caps);
        }
        Check(Convert.ToInt32(Pick(true,true,true,true,true))==672,"XeSS FG NR");
        Check(Convert.ToInt32(Pick(false,true,true,true,true))==416,"FSR fallback");
        Check(Convert.ToInt32(Pick(false,false,true,true,true))==176,"DLSS fallback");
        Check(Convert.ToInt32(Pick(false,false,false,true,true))==0,"no scaler");
        Check(Convert.ToInt32(Pick(true,true,true,false,false))==512,"no fake FG or NR");
        foreach(var card in new[]{("AMD Radeon RX 9070",0x1002,true,false,false,1024),("AMD Radeon RX 6600",0x1002,false,false,false,256),
            ("Intel Arc B580",0x8086,false,false,false,512),("Intel UHD",0x8086,false,false,false,512),
            ("NVIDIA GeForce RTX 2080 Ti",0x10de,false,true,false,16),("NVIDIA RTX 3060",0x10de,false,true,false,16),
            ("NVIDIA RTX 4060 Laptop GPU",0x10de,false,true,true,544),("NVIDIA RTX 5080",0x10de,false,true,true,48)}){
            var dev=Activator.CreateInstance(T("PlaybackAdapters+Device"),All,null,new object[]{card.Item1,(uint)card.Item2,42L,0UL},null);
            var cap=Activator.CreateInstance(T("VideoRtx+Capabilities"),All,null,new object[]{card.Item4,card.Item5,"simulation",false,true,true},null);
            cap.GetType().GetProperty("Device",All).SetValue(cap,dev);
            cap.GetType().GetProperty("Fsr4",All).SetValue(cap,card.Item3);
            Check(Convert.ToInt32(Call(profiles,"Select",film,cap))==card.Item6,"simulated "+card.Item1);
        }
        foreach(var mode in new[]{("Mfg3",3,"Mfg3"),("Mfg4",4,"Mfg4"),("AmdFg",2,"FsrFg"),("IntelFg",2,"XeFg")}){
            bool nv=mode.Item2>2;
            var cap=Activator.CreateInstance(T("VideoRtx+Capabilities"),All,null,new object[]{nv,nv,"sim",false,true,true},null);
            object baseMode=Enum.Parse(T("VideoEffect"),"XeSS");
            object Choose(double target)=>Call(profiles,"NativeRate",baseMode,cap,24d,target);
            Check(Choose(24*mode.Item2).Equals(baseMode),"no untested "+mode.Item1);
            cap.GetType().GetProperty(mode.Item1,All).SetValue(cap,true);
            if(nv)Check(Choose(24*mode.Item2).Equals(baseMode),"MFG requires manual selection "+mode.Item1);
            else Check(Convert.ToInt32(Choose(24*mode.Item2))==(512|Convert.ToInt32(Enum.Parse(T("VideoEffect"),mode.Item3))),"native "+mode.Item1);
            Check(Choose(60).Equals(baseMode),"fractional fallback "+mode.Item1);
        }
        var saved=Read(T("DesktopAppearance"),"Current");
        object Resolve(object preset)=>Call(profiles,"Resolve",saved,preset);
        var fast=Resolve(tv);var quality=Resolve(film);
        Check(!(bool)Read(fast,"DlssQuality") && (int)Read(fast,"RtxStride")==1 && (int)Read(fast,"RtxOutput")==2,"TV 2x every frame");
        Check((bool)Read(quality,"DlssQuality") && (int)Read(quality,"RtxProfile")==0,"cinema keeps quality");
        Check((int)Read(saved,"RtxOutput")==0 && ReferenceEquals(saved,Resolve(Match(false,0))),"manual values intact");
        var prop=saved.GetType().GetProperty("RtxProfile",All);
        prop.SetValue(saved,1);
        Check(ReferenceEquals(saved,Resolve(tv)) && ReferenceEquals(saved,Resolve(film)),"manual wins");
        prop.SetValue(saved,0);
        double Rate(double source,double hz)=>(double)Call(profiles,"Rate",saved,source,hz);
        foreach(var test in new[]{(24,60,48),(24,144,48),(50,144,100),(50,60,60),(25,75,50),(30,120,60),(60,60,60)})
            Check(Rate(test.Item1,test.Item2)==test.Item3,$"{test.Item1} at {test.Item2} Hz -> {test.Item3}");
        Check(Math.Abs(Rate(24000d/1001,144)-48000d/1001)<.001,"film NTSC timing");
        Check(Rate(50,0)==60,"unknown display uses fallback");
        foreach(var profile in new[]{(2,48),(3,72),(4,100),(5,72),(6,24),(7,144),(8,24)}){
            prop.SetValue(saved,profile.Item1);
            Check(Math.Abs(Rate(24,144)-profile.Item2)<.01,"profile "+profile.Item1);
        }
        prop.SetValue(saved,1);
        var requested=saved.GetType().GetProperty("WandTarget",All);
        var above=saved.GetType().GetProperty("WandBeyondHz",All);
        requested.SetValue(saved,96);
        Check(Rate(24,60)==60,"custom respects monitor");
        above.SetValue(saved,true);
        Check(Rate(24,60)==96,"manual opt out");
        above.SetValue(saved,false);
        requested.SetValue(saved,0);
        prop.SetValue(saved,0);
        var controller=Activator.CreateInstance(T("WandQuality"),true);
        Call(controller,"Reset",true);
        void Load(int n,double cost){for(int i=0;i<n;i++)Call(controller,"Observe",cost,false,true,true);}
        Load(45,1.2);
        Check((int)Read(controller,"Level")==0,"hold on load spike");
        Load(20,1.2);
        Check((int)Read(controller,"Level")==1,"lower under sustained load");
        Load(340,.45);
        Check((int)Read(controller,"Level")==0,"upgrade with headroom");
        byte[] a=new byte[128*128*4],b=new byte[a.Length],c=new byte[a.Length];
        Array.Fill(b,(byte)240);
        Check((bool)Call(T("WandInterpolation"),"Cut",a,b,a.Length),"cut");
        Call(T("WandInterpolation"),"Render",a,b,c,128,128,1d/3,true);
        Check(c[0]==80 && c[1]==80 && c[^1]==80,"distinct third");
        Call(T("WandInterpolation"),"Render",a,b,c,128,128,2d/3,true);
        Check(c[0]==160 && c[1]==160 && c[^1]==160,"distinct two thirds");
        Check(!(bool)Call(T("WandInterpolation"),"Project",b,b,c,128,128,.5) && c.SequenceEqual(b),"static hold is not a generated frame");
        for(int k=0;k<a.Length;k++){
            int x=k/4%128;
            a[k]=(byte)(2*x);b[k]=(byte)Math.Max(0,2*x-8);
        }
        Check((bool)Call(T("WandInterpolation"),"Project",a,b,c,128,128,.5) &&
            c[4*(64*128+72)]==132,"outgoing motion before cut");
    }
    static string CinemaMode="";
    static void SoundCheck(object p,object rtx,Action tick)
    {
        double Num(string key)=>(double)Call(p,"Number",key);
        string Value(string key)=>(string)Call(p,"Value",key);
        int Count(string field)=>(int)Field(rtx,field);
        int seconds=Math.Clamp(int.TryParse(Environment.GetEnvironmentVariable("MTDL_SOUND_SECONDS"),out int length)?length:32,10,90);
        var frames=new List<(long at,double pts,int kind)>(seconds*100);
        var audio=new List<(long at,double pts,double sync,double lag,double delay)>();
        var observer=rtx.GetType().GetProperty("ObserveOutput",All);
        bool compareTwo=Environment.GetEnvironmentVariable("MTDL_TWO_SCALERS")=="1";
        int[] markers=compareTwo || CinemaMode==""?Array.Empty<int>():new[]{70,80,90};
        var shots=markers.ToDictionary(x=>x,x=>new byte[1920*1080*4]);
        var savedShots=new HashSet<int>();
        Action<long,double,int> record=(at,pts,type)=>{
            lock(frames){
                frames.Add((at,pts,type));
                int second=(int)Math.Round(pts);
                if(type==0 && Math.Abs(pts-second)<.002 && shots.TryGetValue(second,out var still) && !savedShots.Contains(second)){
                    var pixels=(byte[])Field(rtx,"newer");
                    if(pixels.Length>=still.Length){Buffer.BlockCopy(pixels,0,still,0,still.Length);savedShots.Add(second);}
                }
            }
        };
        var pixelsObserver=rtx.GetType().GetProperty("ObserveFramePixels",All);
        int[] checkpoints=[70,80,90,104,116];
        var images=new Dictionary<(int second,int kind),byte[]>();
        Action<double,int,nint,int,int> sample=(pts,kind,pixels,w,h)=>{
            int second=(int)Math.Round(pts);
            if(w!=1920 || h!=1080 || Math.Abs(pts-second)>.002 || !checkpoints.Contains(second) || images.ContainsKey((second,kind)))return;
            var data=new byte[w*h*4];
            System.Runtime.InteropServices.Marshal.Copy(pixels,data,0,data.Length);
            images.Add((second,kind),data);
        };
        long Wait()=>(long)Field(rtx,"WorkerTicks");
        long waitStart=Wait();
        int workStart=Count("ProcessedCount"),pairs=Count("Midpoints");
        Console.WriteLine($"Audio {Value("current-ao")} {Value("audio-codec-name")} Hz={Value("audio-params/samplerate")} volume={Read(p,"Volume")} mute={Read(p,"Silent")} video={Value("width")}x{Value("height")}");
        Check(Value("current-ao")=="wasapi" && !(bool)Read(p,"Silent") && Num("volume")>0,"WASAPI audio active");
        int cuts=Count("SceneCuts"),skipped=Count("Skipped");
        double drops=Num("frame-drop-count");
        var time=Stopwatch.StartNew();
        observer.SetValue(rtx,record);
        if(compareTwo)pixelsObserver.SetValue(rtx,sample);
        try{
            double next=0;
            while(time.Elapsed.TotalSeconds<seconds){
                tick();
                if(Field(p,"rtx")!=rtx || (bool)Read(p,"Stopped"))throw new Exception("playback interrupted");
                if(time.Elapsed.TotalMilliseconds<next)continue;
                next=time.Elapsed.TotalMilliseconds+41;
                long start=Stopwatch.GetTimestamp();
                double pts=Num("audio-pts");
                long end=Stopwatch.GetTimestamp();
                if(pts>0 && Stopwatch.GetElapsedTime(start,end).TotalMilliseconds<4)
                    audio.Add((start+(end-start)/2,pts,Num("avsync")*1000,Count("LastLag"),Num("audio-delay")*1000));
            }
        }finally{observer.SetValue(rtx,null);if(compareTwo)pixelsObserver.SetValue(rtx,null);}
        double elapsed=time.Elapsed.TotalSeconds;
        lock(frames){
            int work=Count("ProcessedCount")-workStart;
            Console.WriteLine($"WORK batch={work} avgMs={(Wait()-waitStart)*1000d/Stopwatch.Frequency/Math.Max(1,work):F2} nvidiaPairs={Count("Midpoints")-pairs} fgFps={frames.Count(f=>f.kind==1 || f.kind==2)/elapsed:F2}");
            foreach(var shot in savedShots){
                var still=shots[shot];
                using var bmp=new Bitmap(1920,1080,System.Drawing.Imaging.PixelFormat.Format32bppRgb);
                var data=bmp.LockBits(new Rectangle(0,0,1920,1080),System.Drawing.Imaging.ImageLockMode.WriteOnly,bmp.PixelFormat);
                try{System.Runtime.InteropServices.Marshal.Copy(still,0,data.Scan0,still.Length);}finally{bmp.UnlockBits(data);}
                var file=Path.Combine(Environment.GetEnvironmentVariable("MTDL_TEST_OUTPUT"),"Neutral-"+CinemaMode+"-"+shot+"s.png");
                bmp.Save(file,System.Drawing.Imaging.ImageFormat.Png);
                Console.WriteLine($"STILL pts={shot:F5} {file}");
            }
            Check(frames.Count>0 && audio.Count>seconds*10 && audio.Last().pts-audio.First().pts>seconds-.5,"audio and video clocks advance");
            foreach(var image in images){
                using var bmp=new Bitmap(1920,1080,System.Drawing.Imaging.PixelFormat.Format32bppRgb);
                var bits=bmp.LockBits(new Rectangle(0,0,1920,1080),System.Drawing.Imaging.ImageLockMode.WriteOnly,bmp.PixelFormat);
                try{System.Runtime.InteropServices.Marshal.Copy(image.Value,0,bits.Scan0,image.Value.Length);}finally{bmp.UnlockBits(bits);}
                bmp.Save(Path.Combine(Environment.GetEnvironmentVariable("MTDL_TEST_OUTPUT"),$"2x-{CinemaMode}-{image.Key.second}-{image.Key.kind}.png"),System.Drawing.Imaging.ImageFormat.Png);
            }
            var gaps=new List<double>();var errors=new List<double>();
            static double Ms(long dt)=>dt*1000d/Stopwatch.Frequency;
            int j=0;
            for(int i=1;i<frames.Count;i++){
                var frame=frames[i];double gap=Ms(frame.at-frames[i-1].at);
                if(gap>=27)Console.WriteLine($"GAP pts={frame.pts:F4} gap={gap:F2} kind={frames[i-1].kind}->{frame.kind} step={(frame.pts-frames[i-1].pts)*1000:F2}");
                gaps.Add(gap);
                while(j+1<audio.Count && Math.Abs(audio[j+1].at-frame.at)<Math.Abs(audio[j].at-frame.at))j++;
                double delta=Ms(frame.at-audio[j].at);
                if(Math.Abs(delta)<45)errors.Add((frame.pts-audio[j].pts)*1000-delta);
            }
            static double Q(IEnumerable<double> values,double q=.5){
                var sorted=values.OrderBy(x=>x).ToArray();
                return sorted[(int)Math.Round(q*(sorted.Length-1))];
            }
            foreach(var hold in frames.Where(f=>f.kind==3))Console.WriteLine($"HOLD pts={hold.pts:F3}");
            Console.WriteLine($"OUTPUT seconds={elapsed:F3} fps={frames.Count/elapsed:F3} frames={frames.Count} originals={frames.Count(x=>x.kind==0)} generated={frames.Count(x=>x.kind==1)} projected={frames.Count(x=>x.kind==2)} held={frames.Count(x=>x.kind==3)} cuts={Count("SceneCuts")-cuts} missed={Count("Skipped")-skipped} mpvDrops={Num("frame-drop-count")-drops}");
            Console.WriteLine($"INTERVAL median={Q(gaps):F2} p95={Q(gaps,.95):F2} p99={Q(gaps,.99):F2} max={gaps.Max():F2} above40={gaps.Count(x=>x>=40)}");
            Console.WriteLine($"AUDIO samples={audio.Count} from={audio.First().pts:F3} to={audio.Last().pts:F3} correction={Q(audio.Select(a=>a.delay)):F2} residual95={Q(audio.Select(a=>Math.Abs(a.lag-a.delay)),.95):F2} mpv95={Q(audio.Select(a=>Math.Abs(a.sync)),.95):F2} maxMpv={audio.Max(a=>Math.Abs(a.sync)):F2}");
            foreach(var pause in audio.Zip(audio.Skip(1),(a,b)=>(pts:b.pts, gap:Ms(b.at-a.at))).Where(a=>a.gap>70))
                Console.WriteLine($"AUDIOPOLL pts={pause.pts:F4} gap={pause.gap:F2}");
            Console.WriteLine($"CLOCK median={Q(errors):F2} abs95={Q(errors.Select(e=>Math.Abs(e)),.95):F2} max={errors.Max(e=>Math.Abs(e)):F2} first={Q(errors.Take(144)):F2} last={Q(errors.TakeLast(144)):F2}");
            Console.WriteLine(Read(p,"RtxPath"));
            Check(frames.Count/elapsed>44 && frames.Count(f=>f.kind==1 || f.kind==2)/elapsed>20,"48 fps with distinct interpolation slots");
            Check(Q(errors.Select(e=>Math.Abs(e)),.95)<25 && Math.Abs(Q(errors.Take(144))-Q(errors.TakeLast(144)))<20,"A/V tracking");
            if(Environment.GetEnvironmentVariable("MTDL_D3D12VA_TEST")=="1"){
                double[] cutsAt=[69.4167,71.2917,79.9583,89.75,91.4167,99.75];
                var holds=frames.Where(f=>f.kind==3).Select(f=>f.pts).ToArray();
                Check(cutsAt.All(pts=>holds.Any(at=>Math.Abs(pts-at)<.05)),"six known cuts held on GPU");
                var longNearCut=frames.Zip(frames.Skip(1),(a,b)=>(pts:b.pts,gap:Ms(b.at-a.at)))
                    .Count(f=>f.gap>=40 && cutsAt.Any(cut=>Math.Abs(cut-f.pts)<.12));
                Console.WriteLine($"CUTS longGaps={longNearCut} held={holds.Length}");
                Check(longNearCut==0,"six known cuts stay below 40 ms");
            }
            if(Environment.GetEnvironmentVariable("MTDL_XESS_RECOVERY_TEST")=="1"){
                foreach(var (label,start,end) in new[]{("XESS79",79.40,80.05),("XESS92",91.95,92.60)}){
                    var window=frames.Zip(frames.Skip(1),(a,b)=>(pts:b.pts,gap:Ms(b.at-a.at)))
                        .Where(frame=>frame.pts>=start && frame.pts<=end).ToArray();
                    Check(window.Length>=24,$"{label} presents both frame slots");
                    Console.WriteLine($"{label} frames={window.Length} max={window.Max(frame=>frame.gap):F2} above40={window.Count(frame=>frame.gap>=40)}");
                    Check(window.All(frame=>frame.gap<40),$"{label} no presentation gaps >= 40 ms");
                }
            }
            Check(gaps.Max()<50,"no output gaps >= 50ms");
        }
    }
    static object expectedDevice;
    static void Playback(string path,bool live)
    {
        using var form=new Form{ShowInTaskbar=false,StartPosition=FormStartPosition.Manual,Location=new Point(-6100,-2600),ClientSize=new Size(1920,1080)};
        bool mfgTest=Environment.GetEnvironmentVariable("MTDL_STREAMLINE_TEST")=="1";
        if(mfgTest){
            form.Text="MultiTunnelDL · Streamline 3× / 4× · Wiedergabe ohne Ton";
            form.Location=new Point(32,48);
            form.ClientSize=new Size(960,540);
        }
        bool audible=!live && Environment.GetEnvironmentVariable("MTDL_WAND_SOUND")=="1";
        bool compare=mfgTest && audible && Environment.GetEnvironmentVariable("MTDL_DLSS_MINUTE")=="1";
        bool demo=audible && CinemaMode!="";
        bool cancel=false;
        if(audible){
            form.Text=$"Big Buck Bunny · {CinemaMode} + Neural Rendering + FG 2x · Tone on · Esc Completed";
            form.ShowInTaskbar=true;
            form.FormBorderStyle=FormBorderStyle.None;
            var bounds=Screen.PrimaryScreen.Bounds;
            form.Bounds=new Rectangle(bounds.X+(bounds.Width-1920)/2,bounds.Y+(bounds.Height-1080)/2,1920,1080);
            if(demo || compare)form.Bounds=bounds;
            form.KeyPreview=true;
            form.KeyDown+=(_,e)=>{if(e.KeyCode==Keys.Escape)cancel=true;};
            form.FormClosing+=(_,e)=>{cancel=true;e.Cancel=true;};
        }
        using var view=new Panel{Dock=DockStyle.Fill};
        using var bar=new FlowLayoutPanel();
        form.Controls.Add(view);
        var banner=new Label{Height=42,Dock=DockStyle.Top,TextAlign=ContentAlignment.MiddleCenter,
            Font=new Font("Segoe UI",12,FontStyle.Bold),BackColor=Color.FromArgb(24,22,34),ForeColor=Color.White,
            Text="Big Buck Bunny · DLSS + Neural Rendering · GPU is Prepared · Esc Ends"};
        if(compare)form.Controls.Add(banner);else banner.Dispose();
        form.Show();Application.DoEvents();
        if(mfgTest){
            form.Activate();
            if(Environment.GetEnvironmentVariable("MTDL_PROBE_CACHE")!="1"){
                var verify=(Task)Call(T("VideoRtx"),"ProbeDevice",CancellationToken.None,expectedDevice);
                while(!verify.IsCompleted){Application.DoEvents();Thread.Sleep(15);}
                verify.GetAwaiter().GetResult();
                Check((bool)Read(Read(verify,"Result"),"Stream3") && (bool)Read(Read(verify,"Result"),"Stream4"),"Streamline presentation 3x + 4x");
            }
        }
        if(demo || mfgTest){form.Activate();form.BringToFront();Application.DoEvents();}
        using var sink=live?(IDisposable)Activator.CreateInstance(typeof(AiPreferences).Assembly.GetType("MultiTunnelDL.Core.BroadcastSink",true),true):null;
        using var cts=new CancellationTokenSource();
        var feed=live?Task.Run(async()=>{
            using var f=File.OpenRead(path);
            await f.CopyToAsync((Stream)Field(sink,"Video"),cts.Token);
            Call(sink,"Complete");
        }):Task.CompletedTask;
        if(live)Call(sink,"Ready",false);
        using var p=(IDisposable)Activator.CreateInstance(T("TheaterPlayer"),All,null,new object[]{view.Handle,live?null:path,sink,false,true},null);
        using var wand=(Control)Activator.CreateInstance(T("EnhancementWand"),All,null,new object[]{view,bar,(Action<string>)Console.WriteLine,null,null},null);
        Call(wand,"Bind",p);
        Read(p,"Resolution");
        if(audible)p.GetType().GetProperty("Volume",All).SetValue(p,32);
        p.GetType().GetProperty("Silent",All).SetValue(p,!audible);
        Call(p,"Move",live?0:55000,!demo && !compare);
        void Tick(){Application.DoEvents();if(cancel)throw new OperationCanceledException();Call(p,"Pump");Call(wand,"RefreshFrame");Thread.Sleep(2);}
        try{
            long end=Environment.TickCount64+(mfgTest || demo?120000:50000);
            if(compare){
                var ready=(Task)Call(T("VideoRtx"),"ProbeDlss",cts.Token,expectedDevice);
                while(Environment.TickCount64<end && (!ready.IsCompleted || !(bool)Read(p,"Ready") || !(bool)Field(wand,"canShow")))Tick();
                Check(ready.IsCompleted && (bool)Field(wand,"canShow"),"player ready");
                var cap=Read(ready,"Result");
                p.GetType().GetProperty("RtxSupport",All).SetValue(p,cap);
                Console.WriteLine(cap);
                var failures=new List<string>();
                foreach(int multiplier in Environment.GetEnvironmentVariable("MTDL_MFG_ONLY") switch{"3"=>new[]{3},"4"=>new[]{4},_=>new[]{3,4}}){
                    string title=$"Big Buck Bunny    1080p    |    DLSS + Neural Rendering + MFG {multiplier}×    |    24 → {24*multiplier} fps";
                    banner.Text=title+"    ·    Start …";
                    form.Activate();Application.DoEvents();
                    Call(p,"Move",55000,false);
                    object mode=Enum.Parse(T("VideoEffect"),"Dlss, DlssNr, Mfg"+multiplier);
                    Call(wand,"SelectEffect",mode,false);
                    var engine=Field(p,"rtx");
                    Check(engine!=null && Read(p,"Effect").Equals(mode),"bound DLSS NR MFG "+multiplier);
                    int Count(string field)=>(int)Field(engine,field);
                    double Num(string key)=>(double)Call(p,"Number",key);
                    string Value(string key)=>(string)Call(p,"Value",key);
                    var clock=Stopwatch.StartNew();
                    while(Count("Rendered")==0 && Field(p,"rtx")==engine && clock.Elapsed.TotalSeconds<70)Tick();
                    if(Field(p,"rtx")!=engine || Count("Rendered")==0){
                        Console.WriteLine($"Start {multiplier}x failed {Field(engine,"Failure")} {Field(engine,"Status")}");
                        failures.Add("init "+multiplier);continue;
                    }
                    Call(p,"Resume");
                    clock.Restart();
                    while((Count("Generated")<45 || Num("time-pos")<58) && Field(p,"rtx")==engine && clock.Elapsed.TotalSeconds<15)Tick();
                    if(Field(p,"rtx")!=engine || Count("Generated")<45){
                        Console.WriteLine($"No MFG {multiplier}x {Field(engine,"Failure")} {Field(engine,"Status")} focus={form.ContainsFocus}");
                        failures.Add("output "+multiplier);continue;
                    }
                    Call(p,"Move",64000,true);
                    clock.Restart();
                    while((Num("time-pos")<66 || Num("time-pos")>75 || clock.Elapsed.TotalSeconds<1.5) && clock.Elapsed.TotalSeconds<6)Tick();
                    Console.WriteLine($"Audio {Value("current-ao")} {Value("audio-codec-name")} mute={Read(p,"Silent")} volume={Num("volume")} {Read(p,"RtxPath")}");
                    Check(Value("current-ao")=="wasapi" && !(bool)Read(p,"Silent") && Num("volume")>0,"audio on");
                    var observer=engine.GetType().GetProperty("ObserveOutput",All);
                    var batches=new List<(long at,double pts)>();
                    Action<long,double,int> observe=(at,pts,k)=>{lock(batches)batches.Add((at,pts));};
                    var audio=new List<(long at,double pts,double sync,double residual)>();
                    int initial=Count("Rendered"), gen=Count("Generated"),syn=Count("Synthesized");
                    double drops=Num("frame-drop-count"),dec=Num("decoder-frame-drop-count");
                    long gpu=(long)Field(engine,"WorkerTicks");
                    int shown=-1,baseFrames=initial,unfocused=0;
                    clock.Restart();
                    observer.SetValue(engine,observe);
                    try{
                        double next=0;
                        while(clock.Elapsed.TotalSeconds<60 && Field(p,"rtx")==engine){
                            Tick();
                            int sec=(int)clock.Elapsed.TotalSeconds;
                            if(sec!=shown){
                                int total=Count("Rendered");
                                banner.Text=title+$"    ·    {Math.Min(60,sec+1)}/60 s    ·    {(shown<0?"…":(total-baseFrames).ToString())} fps    ·    Esc";
                                shown=sec;baseFrames=total;
                                if(!form.ContainsFocus)unfocused++;
                            }
                            if(clock.Elapsed.TotalMilliseconds<next)continue;
                            next=clock.Elapsed.TotalMilliseconds+25;
                            long stamp=Stopwatch.GetTimestamp();
                            double pts=Num("audio-pts");
                            long after=Stopwatch.GetTimestamp();
                            if(pts>0 && Stopwatch.GetElapsedTime(stamp,after).TotalMilliseconds<5)
                                audio.Add((stamp+(after-stamp)/2,pts,Num("avsync")*1000,Count("LastLag")-Num("audio-delay")*1000));
                        }
                    }finally{observer.SetValue(engine,null);}
                    double seconds=clock.Elapsed.TotalSeconds;
                    int generated=Count("Generated")-gen,totalFrames=Count("Rendered")-initial;
                    double avg=((long)Field(engine,"WorkerTicks")-gpu)*1000d/Stopwatch.Frequency/Math.Max(1,totalFrames-generated);
                    Console.WriteLine($"MFG{multiplier} sec={seconds:F3} fps={totalFrames/seconds:F2} gen={generated} synth={Count("Synthesized")-syn} calls={totalFrames-generated} gpuWait={avg:F2}ms drops={Num("frame-drop-count")-drops} decDrops={Num("decoder-frame-drop-count")-dec} focusLostSec={unfocused} error={Field(engine,"Failure")}");
                    Console.WriteLine(Read(p,"RtxPath"));
                    if(seconds<60 || audio.Count<200 || batches.Count<100 || generated==0){failures.Add("interrupted "+multiplier);continue;}
                    static double Q(IEnumerable<double> values,double p=.5){var a=values.OrderBy(x=>x).ToArray();return a[(int)Math.Round(p*(a.Length-1))];}
                    var gaps=new List<double>();var errors=new List<double>();
                    int j=0,miss=0;
                    lock(batches)for(int i=1;i<batches.Count;i++){
                        var frame=batches[i];
                        double gap=Stopwatch.GetElapsedTime(batches[i-1].at,frame.at).TotalMilliseconds;
                        gaps.Add(gap);
                        miss+=Math.Max(0,(int)Math.Round((frame.pts-batches[i-1].pts)*24)-1);
                        while(j+1<audio.Count && Math.Abs(audio[j+1].at-frame.at)<Math.Abs(audio[j].at-frame.at))j++;
                        double dt=(frame.at-audio[j].at)*1000d/Stopwatch.Frequency;
                        if(Math.Abs(dt)<45)errors.Add((frame.pts-audio[j].pts)*1000-dt);
                    }
                    Console.WriteLine($"BATCH{multiplier} med={Q(gaps):F2} p95={Q(gaps,.95):F2} p99={Q(gaps,.99):F2} max={gaps.Max():F2} over65={gaps.Count(x=>x>65)} over100={gaps.Count(x=>x>100)} missingSource={miss}");
                    double phase=1000d/24*(1-1d/multiplier);
                    Console.WriteLine($"PHASE{multiplier} scheduled={phase:F2} compensatedAbs95={Q(errors.Select(x=>Math.Abs(x-phase)),.95):F2} compensatedMed={Q(errors)-phase:F2}");
                    Console.WriteLine($"AV{multiplier} n={audio.Count} audio={audio.First().pts:F2}..{audio.Last().pts:F2} mpv95={Q(audio.Select(a=>Math.Abs(a.sync)),.95):F2} maxMpv={audio.Max(a=>Math.Abs(a.sync)):F2} lag95 ={Q(audio.Select(a=>Math.Abs(a.residual)),.95):F2} ptsMed={Q(errors):F2} ptsAbs95={Q(errors.Select(x=>Math.Abs(x)),.95):F2} first={Q(errors.Take(120)):F2} last={Q(errors.TakeLast(120)):F2} correction={Field(p,"correction")}");
                }
                if(failures.Count!=0)throw new Exception(string.Join(", ",failures));
                return;
            }
            if(demo){
                Console.WriteLine("CINEMA "+CinemaMode);
                var probe=Environment.GetEnvironmentVariable("MTDL_TWO_SCALERS")=="1"?
                    (Task)Call(T("VideoRtx"),"ProbeTwoScalers",cts.Token,Read(p,"PlaybackDevice")):
                    (Task)Call(T("VideoRtx"),"Probe",cts.Token);
                while(Environment.TickCount64<end && (!probe.IsCompleted || !(bool)Read(p,"Ready") || !(bool)Field(wand,"canShow")))Tick();
                Check(probe.IsCompleted && (bool)Field(wand,"canShow"),"player ready");
                var caps=Read(probe,"Result");
                Console.WriteLine(caps);
                p.GetType().GetProperty("RtxSupport",All).SetValue(p,caps);
                Call(p,"Resume");
                Call(wand,"Cinema",Enum.Parse(T("VideoEffect"),CinemaMode));
                Check((bool)Read(p,"RtxBound"),"cinema activated");
            }
            string previous="";
            while(Environment.TickCount64<end && !(bool)Read(p,"Stopped")){
                Tick();
                var backend=Field(p,"rtx");
                if(backend!=null){
                    var pipeline=(string)Field(backend,"PathInfo");
                    if(previous!=pipeline){Console.WriteLine("Route "+pipeline);previous=pipeline;}
                    if((int)Field(backend,"Rendered")>=(demo?260:180))break;
                }
            }
            var route=(string)Read(p,"RtxPath");
            Console.WriteLine(route);
            if(expectedDevice!=null){
                Check(expectedDevice.Equals(Read(p,"PlaybackDevice")),"selected player GPU");
                Check(expectedDevice.Equals(Read(Read(p,"RtxSupport"),"Device")),"selected probe GPU");
                Check((bool)Read(p,"RtxBound"),"GPU chain bound");
                var stream=Field(p,"rtx");
                Check(expectedDevice.Equals(Field(stream,"gpu")),"selected worker GPU");
                if(Environment.GetEnvironmentVariable("MTDL_NATIVE_FG")=="1"){
                    Console.WriteLine(Read(p,"RtxSupport"));
                    foreach(var name in mfgTest?new[]{"Mfg3","Mfg4"}:new[]{"FsrFg","XeFg","Mfg3","Mfg4"}){
                        if(mfgTest){
                            Check((bool)Read(Read(p,"RtxSupport"),"StreamChecked"),"cached verification");
                            form.Activate();
                            if(!(bool)Call(p,"SupportsEffect",Enum.Parse(T("VideoEffect"),name)))throw new Exception("Unavailable "+name);
                            if(((Enum)Read(p,"Effect")).HasFlag((Enum)Enum.Parse(T("VideoEffect"),name)))
                                Call(wand,"ToggleRtx",Enum.Parse(T("VideoEffect"),"DlssFg"));
                        }
                        object mode=Enum.Parse(T("VideoEffect"),name);
                        if(!(bool)Call(p,"SupportsEffect",mode)){Console.WriteLine("Disabled "+name);continue;}
                        Call(wand,"ToggleRtx",mode);
                        var engine=Field(p,"rtx");
                        Check(engine!=null && ((Enum)Read(p,"Effect")).HasFlag((Enum)mode),"bound "+name);
                        int Count(string x)=>(int)Field(engine,x);
                        var timerNative=Stopwatch.StartNew();
                        while(Count("Rendered")<65 && Field(p,"rtx")==engine && timerNative.Elapsed.TotalSeconds<(mfgTest?55:28))Tick();
                        int initial=Count("Rendered"),created=Count("Generated");
                        timerNative.Restart();
                        while(Field(p,"rtx")==engine && timerNative.Elapsed.TotalSeconds<5)Tick();
                        Console.WriteLine($"NATIVE {name} focus={form.ContainsFocus} fps={(Count("Rendered")-initial)/timerNative.Elapsed.TotalSeconds:F2} generated={Count("Generated")-created} local={Count("Synthesized")} failure={Field(engine,"Failure")} path={Field(engine,"PathInfo")}");
                        Check(Field(p,"rtx")==engine && Count("Generated")-created>=15 && Count("Synthesized")==0,"confirmed "+name);
                    }
                    return;
                }
                int V(string name)=>(int)Field(stream,name);
                int startFrames=V("Rendered"), gen=V("Generated"), synth=V("Synthesized"), skip=V("Skipped");
                var watch=Stopwatch.StartNew();
                while(watch.Elapsed.TotalSeconds<7){
                    Tick();
                    if(Field(p,"rtx")!=stream)throw new Exception("renderer stopped");
                }
                Console.WriteLine($"Adapter {Read(p,"AdapterName")} Hz={Read(p,"DisplayRate")} fps={(V("Rendered")-startFrames)/watch.Elapsed.TotalSeconds:F2} generated={V("Generated")-gen} synth={V("Synthesized")-synth} skipped={V("Skipped")-skip}");
                Console.WriteLine(Read(p,"RtxPath"));
                Check(V("Rendered")>startFrames,"movie output");
                var caps=Read(p,"RtxSupport");
                Check((bool)Call(p,"SupportsEffect",Enum.Parse(T("VideoEffect"),"Fsr4"))==(bool)Read(caps,"Fsr4"),"FSR 4 availability matches probe");
                if(!(bool)Read(caps,"Fg")){
                    foreach(bool target in new[]{false,true}){
                        Check((bool)Read(wand,"MotionOn")!=target,"motion indicator before toggle");
                        Call(wand,"ToggleMotion");
                        var settleMotion=Stopwatch.StartNew();
                        while(settleMotion.ElapsedMilliseconds<700)Tick();
                        int beforeGen=V("Generated"),beforeFrames=V("Rendered");
                        while(settleMotion.ElapsedMilliseconds<1650)Tick();
                        Check((bool)Read(wand,"MotionOn")==target && Field(p,"rtx")==stream &&
                            V("Rendered")>beforeFrames && (V("Generated")>beforeGen)==target,"local motion "+target+" keeps scaler");
                    }
                }
                return;
            }
            Check((bool)Read(p,"RtxBound") && (int)Field(Field(p,"rtx"),"Generated")>=20,"generated frames");
            if(demo){
                var engine=Field(p,"rtx");
                Check(route.Contains(CinemaMode=="Dlss"?"DLSS 1280×720":CinemaMode=="Fsr"?"FSR 3.1 1280×720":"XeSS 1280×720") && route.Contains("NR ") && (route.Contains("up to 48 fps") || route.Contains("Target 48 fps")),"selected scaler and NR + FG");
                int f=(int)Field(engine,"LastFilters");
                Check((f&6)==6 && ((f>>3)&7)==0 && (f&(1<<29))!=0,"neural details + denoise + original colors + deband");
                var meter=(Form)Field(wand,"meter");
                var layer=(Form)Field(wand,"layer");
                Console.WriteLine($"UI focus={form.ContainsFocus} wand={layer?.Visible} stats={meter?.Visible} bounds={form.Bounds}");
                if(meter!=null)Console.WriteLine(string.Join(" / ",(string[])Field(meter,"rows")));
                Check(((int[])Read(Read(p,"Colors"),"Values")).All(value=>value==0),"neutral by default");
                if(Environment.GetEnvironmentVariable("MTDL_DX12_TEST")=="1")
                    Check((bool)Read(engine,"DirectDx12") && route.Contains("DX12-Direktausgabe"),"actual DX12 output");
                if(Environment.GetEnvironmentVariable("MTDL_NR_TEXTURE_TEST")=="1")
                    Check(route.Contains("NR-GPU texture"),"NR confirmed on shared GPU texture");
                if(Environment.GetEnvironmentVariable("MTDL_D3D12VA_TEST")=="1")
                    Check((bool)Read(engine,"UsingD3D12VA") && route.Contains("GPU motion data"),"D3D12VA decode and GPU motion");
                bool compareTwo=Environment.GetEnvironmentVariable("MTDL_TWO_SCALERS")=="1";
                if(CinemaMode=="Dlss" && !compareTwo){
                    using var uiTimer=new System.Windows.Forms.Timer{Interval=160};
                    static IEnumerable<Control> AllInside(Control parent){
                        foreach(Control c in parent.Controls){yield return c;foreach(var x in AllInside(c))yield return x;}
                    }
                    bool ok=false;
                    uiTimer.Tick+=(_,_)=>{
                        uiTimer.Stop();
                        var dialog=Application.OpenForms.Cast<Form>().FirstOrDefault(x=>x.Text=="Colours and sharpness");
                        if(dialog==null)return;
                        try{
                            var all=AllInside(dialog).ToArray();
                            var sliders=all.OfType<TrackBar>().ToArray();
                            foreach(var slider in sliders)slider.Value=15;
                            ok=sliders.Length==9 && ((int[])Read(Read(p,"Colors"),"Values")).All(value=>value==15);
                            all.OfType<Button>().Single(x=>x.Text=="Originalfarben").PerformClick();
                            ok=ok && ((int[])Read(Read(p,"Colors"),"Values")).All(value=>value==0);
                            sliders[0].Value=-20;
                        }finally{dialog.DialogResult=DialogResult.Cancel;}
                    };
                    uiTimer.Start();
                    Call(wand,"ColorDialog",p);
                    Check(ok && ((int[])Read(Read(p,"Colors"),"Values")).All(value=>value==0),"9 sliders, preview, reset and cancel");
                }
                var sharp=Call(T("VideoTone"),"From",(object)new[]{0,0,0,0,0,0,0,0,20});
                if(!compareTwo){
                    Call(p,"SetColors",sharp);
                    Console.WriteLine("Finishing sharpness 20, color controls at zero");
                }
                Call(p,"Move",65000,true);
                var settle=Stopwatch.StartNew();
                while(settle.ElapsedMilliseconds<1800)Tick();
                try{
                    if(Environment.GetEnvironmentVariable("MTDL_DX12_SNAPSHOT_ONLY")!="1")
                        SoundCheck(p,engine,Tick);
                }finally{
                    if(Environment.GetEnvironmentVariable("MTDL_DX12_TEST")=="1" && Field(p,"rtx")==engine){
                        using var still=(Bitmap)Call(engine,"LiveSnapshot");
                        Check(still!=null && still.Width==1920 && still.Height==1080,"on-demand DX12 snapshot");
                        int[] points=[127,395,771,1003];
                        var reference=points.Select(y=>still.GetPixel(840,y)).ToArray();
                        var snapshotWait=Stopwatch.StartNew();
                        while(snapshotWait.ElapsedMilliseconds<300)Tick();
                        Check(reference.SequenceEqual(points.Select(y=>still.GetPixel(840,y))),"snapshot owns pixels after further playback");
                        string prefix=Environment.GetEnvironmentVariable("MTDL_D3D12VA_TEST")=="1"?"D3D12VA-":"DX12-";
                        still.Save(Path.Combine(Environment.GetEnvironmentVariable("MTDL_TEST_OUTPUT"),
                            prefix+CinemaMode+"-BigBuckBunny.png"),System.Drawing.Imaging.ImageFormat.Png);
                    }
                }
                return;
            }
            Check(route.Contains(live?"XeSS 960×540 on 1920×1080":"XeSS 1280×720 on 1920×1080"),"automatic internal size");
            Check(route.Contains(live?"up to 100 fps":"up to 48 fps"),"target fps");
            var rtx=Field(p,"rtx");
            if(audible){SoundCheck(p,rtx,Tick);return;}
            int N(string field)=>(int)Field(rtx,field);
            int start=N("Rendered"),startGen=N("Generated"),startSynth=N("Synthesized"),last=start;
            var timer=System.Diagnostics.Stopwatch.StartNew();
            double lastAt=0,max=0,skew=0;
            int over40=0;
            Console.WriteLine($"GPU {Read(p,"AdapterName")} Monitor {Read(p,"DisplayRate")} Hz");
            while(timer.Elapsed.TotalSeconds<18){
                Tick();
                if(Field(p,"rtx")!=rtx)throw new Exception("effect stopped");
                int count=N("Rendered");
                if(last!=count){
                    double stamp=timer.Elapsed.TotalMilliseconds,gap=stamp-lastAt;
                    if(gap>40)over40++;
                    max=Math.Max(max,gap);last=count;lastAt=stamp;
                }
                skew=Math.Max(skew,Math.Abs(N("LastLag")-(int)Field(p,"correction")));
            }
            double elapsed=timer.Elapsed.TotalSeconds;
            Console.WriteLine($"RESULT seconds={elapsed:F3} frames={N("Rendered")-start} fps={(N("Rendered")-start)/elapsed:F2} generated={N("Generated")-startGen} synth={N("Synthesized")-startSynth} maxgap={max:F1} gaps40={over40} skipped={N("Skipped")} cuts={N("SceneCuts")} avEstimateMax={skew} delay={Field(p,"correction")} cpu={N("CpuTime")} worker={N("WorkerWait")}");
            Console.WriteLine(Read(p,"RtxPath"));
            Check((N("Rendered")-start)/elapsed>(live?93:44),"output throughput");
            if(!live)Check(N("Generated")-startGen>300 && N("Synthesized")==startSynth,"2x film output");
            {
                var cfg=Read(T("DesktopAppearance"),"Current");
                void Set(string name,object value)=>cfg.GetType().GetProperty(name,All).SetValue(cfg,value);
                Set("WandDetectHz",false);
                Set("WandMonitorHz",60);
                foreach(bool portable in live?new[]{false}:new[]{false,true}){
                    if(portable)Call(wand,"SelectEffect",Enum.Parse(T("VideoEffect"),"LocalFrames"),false);
                    else Call(p,"ConfigureRtx",cfg);
                    long settle=Environment.TickCount64+1600;
                    while(Environment.TickCount64<settle)Tick();
                    rtx=Field(p,"rtx");
                    Check(rtx!=null,"60Hz binding");
                    int baseCount=N("Rendered");
                    timer.Restart();
                    while(timer.Elapsed.TotalSeconds<7)Tick();
                    double actual=(N("Rendered")-baseCount)/timer.Elapsed.TotalSeconds;
                    Console.WriteLine($"60 Hz portable={portable} measured={actual:F2} {Read(p,"RtxPath")}");
                    Check((live?actual>55 && actual<62:actual>44 && actual<50) && Field(p,"rtx")==rtx,"60 Hz simulation");
                }
                Set("WandDetectHz",true);
            }
            Call(wand,"SelectEffect",Enum.Parse(T("VideoEffect"),"Native"),false);
            long until=Environment.TickCount64+1150;
            while(Environment.TickCount64<until)Tick();
            Check(!(bool)Read(p,"RtxBound") && Read(p,"Effect").ToString()=="Native","manual override retained");
        }finally{cts.Cancel();if(sink!=null)sink.Dispose();}
    }
    [STAThread] static void Main(string[] args)
    {
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Cases();
        if(args.Length==0)return;
        if(args[0]=="devices"){
            foreach(var d in (Array)Call(T("PlaybackAdapters"),"Devices")){
                Console.WriteLine("GPU "+d);
                var task=(Task)Call(T("VideoRtx"),"ProbeDevice",CancellationToken.None,d);
                task.GetAwaiter().GetResult();
                var cap=Read(task,"Result");
                Console.WriteLine(cap);
                var plan=Call(T("WandProfiles"),"Select",Enum.Parse(T("WandPreset"),"Cinema24"),cap);
                Console.WriteLine("Auto "+Call(T("TheaterPlayer"),"EffectName",plan));
                Check((bool)Read(cap,"Package4"),"FSR 4 present");
                Check((bool)Read(cap,"Fsr") || (bool)Read(cap,"Xess") || (bool)Read(cap,"Sr"),"real scaler available");
            }
            return;
        }
        string root=Environment.GetEnvironmentVariable("MTDL_TEST_OUTPUT");
        if(Storage.Root!=root || !Directory.Exists(root) || File.Exists(Path.Combine(root,"benutzer-v1.bin")))throw new IOException("test area");
        bool demo=Environment.GetEnvironmentVariable("MTDL_CINEMA")=="1";
        string profile=Path.Combine(root,"ai-privacy.json");
        using(var f=new FileStream(profile,FileMode.CreateNew,FileAccess.Write,FileShare.None))
            System.Text.Json.JsonSerializer.Serialize(f,new AiPreferences(true,false){EnhanceVideo=!demo && Environment.GetEnvironmentVariable("MTDL_DLSS_MINUTE")!="1",WandOverlay=demo,ParallelVideoAndText=true});
        try{
            var saved=Read(T("DesktopAppearance"),"Current");
            if(args.Length==1 && args[0]=="setup"){
                var type=T("PlayerGpuSetup");
                using var entry=(Button)Call(type,"Entry");
                Check(entry.Name=="PlayerGpuSetup" && entry.Text.Contains("Magical wand"),"dependency settings entry");
                var list=(Array)Call(T("PlaybackAdapters"),"Devices");
                object rtx=list.Cast<object>().First(d=>(bool)Read(d,"Nvidia"));
                Check(!(bool)Call(type,"Missing",rtx),"configured PC avoids first-use prompt");
                using var dialog=(Form)Activator.CreateInstance(type,All,null,new[]{rtx},null);
                dialog.StartPosition=FormStartPosition.Manual;
                dialog.Location=new Point(-5200,-2600);
                dialog.Show();
                var timer=Stopwatch.StartNew();
                do{Application.DoEvents();Thread.Sleep(15);}while((bool)Field(dialog,"busy") && timer.Elapsed.TotalSeconds<15);
                Check(!(bool)Field(dialog,"busy"),"local file check completed");
                foreach(string key in new[]{"core","mfg","nr"}){
                    var item=(Control)Field(dialog,key);
                    Console.WriteLine(item.Text);
                    Check(item.Text.Contains("Tested"),"verified "+key);
                }
                Check(!((Button)Field(dialog,"install")).Enabled && ((Button)Field(dialog,"check")).Enabled,"no duplicate install and GPU check available");
                var close=(Button)Field(dialog,"close");
                Check(close.Visible && close.Enabled && close.PointToScreen(Point.Empty).Y<dialog.Bottom,"close action reachable");
                dialog.Close();
                return;
            }
            if(Environment.GetEnvironmentVariable("MTDL_GPU_SMOKE")=="1"){
                if(demo || args.Length!=1 || !File.Exists(args[0]))throw new IOException("Local movie required");
                var errors=new List<Exception>();
                foreach(var d in (Array)Call(T("PlaybackAdapters"),"Devices")){
                    if(Environment.GetEnvironmentVariable("MTDL_STREAMLINE_TEST")=="1" && !(bool)Read(d,"Nvidia"))continue;
                    Console.WriteLine("Movie GPU "+d);
                    expectedDevice=d;
                    saved.GetType().GetProperty("PlaybackAdapter",All).SetValue(saved,Read(d,"Name"));
                    try{Playback(args[0],false);}catch(Exception e){Console.WriteLine(e);errors.Add(e);}
                }
                if(errors.Count>0)throw new AggregateException(errors);
                return;
            }
            var gpu=Array.Find((string[])Call(T("PlaybackAdapters"),"Names"),n=>n.StartsWith("NVIDIA"));
            saved.GetType().GetProperty("PlaybackAdapter",All).SetValue(saved,gpu);
            if(demo){
                if(args.Length!=1 || !File.Exists(args[0]) || Environment.GetEnvironmentVariable("MTDL_WAND_SOUND")!="1")throw new IOException("Local movie required");
                var failures=new List<Exception>();
                foreach(string name in Environment.GetEnvironmentVariable("MTDL_XESS_ONLY")=="1"?new[]{"XeSS"}:
                    Environment.GetEnvironmentVariable("MTDL_DX12_DLSS_ONLY")=="1"?new[]{"Dlss"}:Environment.GetEnvironmentVariable("MTDL_TWO_SCALERS")=="1"?new[]{"XeSS","Dlss"}:new[]{"Dlss","XeSS","Fsr"}){
                    CinemaMode=name;
                    try{Playback(args[0],false);}
                    catch(OperationCanceledException){throw;}
                    catch(Exception ex){Console.WriteLine(ex);failures.Add(ex);}
                }
                if(failures.Count>0)throw new AggregateException(failures);
            }else foreach(var path in args)Playback(path,path.EndsWith(".ts"));
        }catch(OperationCanceledException){Console.WriteLine("User cancelled");}
        finally{File.Delete(profile);}
    }
}
