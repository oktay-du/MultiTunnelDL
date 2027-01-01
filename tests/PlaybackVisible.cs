// Interactive player diagnostic. Only the selected local clip and the two
// public HLS feeds below. No application startup, listeners or profile writes.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Reflection;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using MultiTunnelDL.Core;
internal static class PlaybackVisible
{
    const BindingFlags All=BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Instance|BindingFlags.Static;
    static readonly Assembly app=Assembly.LoadFile(Path.Combine(Environment.GetEnvironmentVariable("MTDL_TEST_BUILD"),"MultiTunnelDL.dll"));
    static Type T(string s)=>app.GetType(s,true);
    static object Run(object o,string name,params object[] args)=>(o as Type??o.GetType()).GetMethod(name,All).Invoke(o is Type?null:o,args);
    static object Read(object o,string name)=>o.GetType().GetProperty(name,All).GetValue(o);
    static object Field(object o,string name)=>o.GetType().GetField(name,All).GetValue(o);
    static Form form;
    static Label headline,stats;
    static Panel surface;
    static bool quit,skip;
    static bool FullHd=>Environment.GetEnvironmentVariable("MTDL_TV_1080")=="1";
    static bool Fast=>Environment.GetEnvironmentVariable("MTDL_TV_FAST")=="1";
    static async Task Feed(string url,object sink,CancellationToken stop)
    {
        var pipe=(Stream)Field(sink,"Video");
        var origin=new Uri(url);
        using var web=new HttpClient(new HttpClientHandler{AllowAutoRedirect=false,UseCookies=false}){Timeout=TimeSpan.FromSeconds(14)};
        var seen=new HashSet<string>();
        try{
            bool start=true;
            while(!stop.IsCancellationRequested){
                var lines=(await web.GetStringAsync(origin,stop)).Split('\n').Select(s=>s.Trim())
                    .Where(s=>s.EndsWith(".ts",StringComparison.OrdinalIgnoreCase)).ToArray();
                if(lines.Length==0)throw new IOException("No TS segments");
                // On the first fetch discard older segments permanently. Replaying
                // them on refresh would rewind the transport time stamps.
                if(start)foreach(var old in lines.SkipLast(2))seen.Add(old);
                foreach(string line in lines){
                    if(!seen.Add(line))continue;
                    var uri=new Uri(origin,line);
                    if(uri.Scheme!="https" || uri.Host!=origin.Host || !uri.IsDefaultPort || uri.UserInfo!="")throw new IOException();
                    var bytes=await web.GetByteArrayAsync(uri,stop);
                    if(bytes.Length==0 || bytes[0]!=0x47)throw new IOException("TS");
                    await pipe.WriteAsync(bytes.AsMemory(),stop);
                    Console.WriteLine($"segment {seen.Count} {bytes.Length} {DateTime.Now:T}");
                    if(start)Run(sink,"Ready",false);
                    start=false;
                }
                await Task.Delay(1800,stop);
            }
        }catch(Exception ex){if(!stop.IsCancellationRequested)Console.WriteLine("Stream "+ex.GetType().Name+" "+ex.Message);}
        finally{if(!stop.IsCancellationRequested)Run(sink,"Complete");}
    }
    static void Show(string source,object support)
    {
        skip=false;
        var route=source.Split('-');source=route[0];
        string sr=route.Length>1?route[1]:"DLSS";
        bool movie=source=="film";
        string title=movie?"Big Buck Bunny":source=="dw"?"DW · Live-TV":"France 24 · Live-TV";
        headline.Text=title+"    |    Wiedergabe startet …";stats.Text="";Application.DoEvents();
        using var token=new CancellationTokenSource();
        using var sink=movie?null:(IDisposable)Activator.CreateInstance(typeof(AiPreferences).Assembly.GetType("MultiTunnelDL.Core.BroadcastSink",true),true);
        if(FullHd && source!="dw")throw new ArgumentException("1080p50 requires DW");
        string dw="https://dwamdstream103.akamaized.net/hls/live/2015526/dwstream103/"+(FullHd?"stream05":"stream04")+"/streamPlaylist.m3u8";
        var feed=movie?Task.CompletedTask:Feed(source=="dw"?dw:"https://live.france24.com/hls/live/2037218/F24_EN_HI_HLS/master_2300.m3u8",sink,token.Token);
        string path=movie?Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyVideos),"big_buck_bunny_1080p_h264.mov"):null;
        using var p=(IDisposable)Activator.CreateInstance(T("TheaterPlayer"),All,null,new object[]{surface.Handle,path,sink,false,true},null);
        double N(string s)=>(double)Run(p,"Number",s);
        string V(string s)=>(string)Run(p,"Value",s);
        var timer=Stopwatch.StartNew();
        void Log(string s)=>Console.WriteLine($"{source} {timer.Elapsed.TotalSeconds:F2} {s}");
        void Tick(){Application.DoEvents();Run(p,"Pump");Thread.Sleep(3);}
        try{
            T("TheaterPlayer").GetProperty("Volume",All).SetValue(p,32);
            Run(p,"Move",movie?55000:0,true);
            while(!quit&&!skip && !(bool)Read(p,"HasVideo") && timer.ElapsedMilliseconds<22000)Tick();
            if(quit||skip)return;
            if(!(bool)Read(p,"HasVideo"))throw new IOException("Video missing");
            var prefs=new AiPreferences(true,false){EnhanceVideo=true,VideoDenoise=true,VideoStrength=75};
            int selected=160+(sr=="FSR"?256:sr=="XeSS"?512:16);
            T("TheaterPlayer").GetProperty("Neural",All).SetValue(p,true);
            Log("Test "+sr+" "+(FullHd?"1080p50":"standard")+" "+(Fast?"2x":"1.5x"));
            if(FullHd && (N("width")!=1920 || N("height")!=1080 || Math.Abs(N("container-fps")-50)>.01))
                throw new InvalidDataException("Source is not 1080p50");
            var full=Enum.ToObject(T("VideoEffect"),selected);
            T("TheaterPlayer").GetProperty("RtxSupport",All).SetValue(p,support);
            int stage=0;
            double start=timer.Elapsed.TotalSeconds,phase=start,now=start,lastCheck=0,lastStat=0,firstPts=0,firstDrops=0;
            int initial=0,initialMid=0,prev=0,cur=0,mid=0,frames=0,missing=0;
            object backend=null;
            var gaps=new List<double>();var av=new List<double>();var delays=new List<double>();
            double lastFrame=0,lastPts=0;
            var signedOffset=new List<double>();
            string fmt="";
            var residual=new List<double>();var sourceWait=new List<double>();var workerWait=new List<double>();
            double Quant(List<double> a,double q)=>a.Count==0?double.NaN:a.OrderBy(x=>x).ElementAt((int)((a.Count-1)*q));
            void Reset(){
                phase=now;initial=cur;initialMid=mid;prev=cur;frames=missing=0;lastFrame=0;
                signedOffset.Clear();residual.Clear();sourceWait.Clear();workerWait.Clear();gaps.Clear();av.Clear();delays.Clear();firstPts=lastPts=N("time-pos");firstDrops=N("frame-drop-count");
            }
            void Summary(string part){
                if(backend!=null){
                    var control=(Control)Field(backend,"surface");
                    Log($"surface={control?.Visible} size={control?.ClientSize} timing={V("video-timing-offset")} applied={Read(p,"RtxPath")} controls={Field(backend,"controls")}");
                }
                Log($"{part} seconds={now-phase:F2} media={N("time-pos")-firstPts:F2} frames={frames} generated={mid-initialMid} coalesced={missing} drops={N("frame-drop-count")-firstDrops} p50={Quant(gaps,.5):F1} p95={Quant(gaps,.95):F1} p99={Quant(gaps,.99):F1} max={Quant(gaps,1):F1} gaps20={gaps.Count(x=>x>20)} gaps40={gaps.Count(x=>x>40)} gaps80={gaps.Count(x=>x>80)} avN={av.Count} absAVp95={Quant(av,.95):F1} absAVmax={Quant(av,1):F1} audioDelay={Quant(delays,.5):F1} ao={V("current-ao")} hw={V("hwdec-current")} effect={Read(p,"Effect")} residualP95={Quant(residual,.95):F1} residualMax={Quant(residual,1):F1} captureP50={Quant(sourceWait,.5):F1} workerP50={Quant(workerWait,.5):F1} workerP95={Quant(workerWait,.95):F1} timingStart={Quant(signedOffset.Take(15).ToList(),.5):F1} timingEnd={Quant(signedOffset.TakeLast(15).ToList(),.5):F1} avP95ms={Quant(av,.95):F3} avMaxms={Quant(av,1):F3}");
            }
            Reset();
            double sampleAt=0;
            while(!quit && !skip && now-start<80){
                Tick();now=timer.Elapsed.TotalSeconds;
                if((bool)Read(p,"Error") || (bool)Read(p,"Stopped")){Log("End");break;}
                if(stage==0 && now-start>5){
                    Summary("original");
                    fmt=$"{V("width")} × {V("height")}  ·  {N("container-fps"):0.##} fps";
                    Log(fmt+" "+V("video-params/gamma")+" displayHz="+V("display-fps")+" audio="+V("audio-codec-name")+" "+V("avsync")+" "+Read(p,"AdapterName"));
                    if(!(bool)Run(p,"SupportsEffect",full))throw new Exception("Combination not available");
                    T("TheaterPlayer").GetProperty("Neural",All).SetValue(p,true);
                    T("TheaterPlayer").GetProperty("Look",All).SetValue(p,Enum.ToObject(T("PictureLook"),1));
                    Run(p,"ChooseEffect",full);Run(p,"Enhance",true,prefs,false);
                    stage=1;Reset();
                }
                object worker=Field(p,"rtx");
                if(backend!=worker){
                    backend=worker;cur=mid=0;
                    if(stage>1)stage=1;
                }
                double pts=backend==null?N("time-pos"):0;
                if(backend!=null){
                    cur=(int)Field(backend,"Rendered");mid=(int)Field(backend,"Generated");
                    if(now-phase>.45 && stage==1 && now>=sampleAt){
                        Log($"Start-up {Field(backend,"Status")} {Field(backend,"SourceWait")} + {Field(backend,"WorkerWait")} ms");
                        sampleAt=now+.85;
                    }
                    if(stage==1 && cur>0){stage=2;Reset();sampleAt=0;Log("First image "+Read(p,"Effect")+" sw="+V("screenshot-sw"));}
                }
                if(stage!=1){
                    if(backend==null && Math.Abs(pts-lastPts)>.002)cur++;
                    if(cur!=prev){
                        if(lastFrame>0)gaps.Add((now-lastFrame)*1000);
                        frames+=cur-prev;missing+=Math.Max(0,cur-prev-1);prev=cur;lastFrame=now;
                    }
                    lastPts=pts;
                }
                if(now-lastCheck>.8 && stage!=0){
                    lastCheck=now;
                    string note=(string)Run(p,"CheckEffects",prefs);
                    if(note!=null){
                        if(backend!=null)Log($"Worker {Field(backend,"Failure")} {Field(backend,"PathInfo")}");Summary("before downwards");Log("Fallback "+note);
                        stage=Field(p,"rtx")==null?3:1;backend=null;cur=mid=0;Reset();continue;
                    }
                }
                if(now-lastStat>.2){
                    lastStat=now;
                    double skew=N("avsync")*1000,delay=N("audio-delay")*1000;
                    if(stage!=1 && now-phase>1 && V("avsync").Length>0){av.Add(Math.Abs(skew));delays.Add(delay);}
                    if(stage==2 && now-phase>1 && (int)Field(backend,"LastLag")>0){
                        signedOffset.Add((int)Field(backend,"LastLag")-delay);
                        residual.Add(Math.Abs((int)Field(backend,"LastLag")-delay));
                        sourceWait.Add((int)Field(backend,"SourceWait"));workerWait.Add((int)Field(backend,"WorkerWait"));
                    }
                    if(stage==2 && now>=sampleAt){sampleAt=now+(now-phase<4?.45:5);Log($"Stats {Field(backend,"Status")} / {frames} / {Field(backend,"PathInfo")} raw={Field(backend,"RawTime")} blit={Field(backend,"DrawTime")}");}
                    string state=stage==0?"Original":stage==1?"GPU is starting …":stage==3?"Downshift to detail filters":Convert.ToInt32(Read(p,"Effect"))==selected?("NR + "+sr+" + FG + Filter"):"Reduced · "+Read(p,"Effect");
                    headline.Text=$"{title}   {fmt}   |   {state}"+(backend!=null && stage==2?"   ·   "+string.Join(" · ",Field(backend,"Status").ToString().Split(" · ").Take(2)):"");
                    stats.Text=$"{frames/Math.Max(.1,now-phase):0.0} Bilder/s   ·   {mid} Zwischenbilder   ·   A/V {skew:+0;-0;0} ms   ·   Tonkorrektur {delay:0} ms · Next [N] End [Esc]";
                }
                if((stage==2 && now-phase>(Convert.ToInt32(Read(p,"Effect"))==selected?30:5))||(stage==3 && now-phase>10))break;
            }
            Summary("RESULTS");
            if(FullHd && !quit && !skip && (stage!=2 || now-phase<30 || Convert.ToInt32(Read(p,"Effect"))!=selected ||
                !Read(p,"RtxPath").ToString().Contains("Issued by 1920×1080") || av.Count==0))
                throw new InvalidOperationException("Incomplete 1080p run");
        }finally{token.Cancel();if(sink!=null)sink.Dispose();}
    }
    [STAThread] static int Main(string[] args)
    {
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);Application.EnableVisualStyles();
        using var window=new Form{Text="MultiTunnelDL   /   RTX 4060    ·    Wiedergabetest",BackColor=Color.FromArgb(20,19,28),StartPosition=FormStartPosition.CenterScreen,KeyPreview=true};
        form=window;
        var area=Screen.PrimaryScreen.WorkingArea;
        int width=Math.Min(area.Width-100,1280);
        form.ClientSize=new Size(width,Math.Min(area.Height-100,width*9/16+94));
        Label Row(DockStyle dock,int h,Color c)=>new Label{Dock=dock,Height=h,ForeColor=c,TextAlign=ContentAlignment.MiddleLeft,Padding=new Padding(16,0,0,0),Font=new Font("Segoe UI",h>44?12:10,FontStyle.Bold),AutoEllipsis=true};
        headline=Row(DockStyle.Top,50,Color.White);stats=Row(DockStyle.Bottom,44,Color.FromArgb(179,226,216));
        surface=new Panel{Dock=DockStyle.Fill,BackColor=Color.Black};
        form.Controls.AddRange(new Control[]{surface,headline,stats});
        if(FullHd){
            // No resize of the final 1920x1080 texture to make room for the diagnostic bars.
            var bounds=Screen.PrimaryScreen.Bounds;
            if(bounds.Width<1920 || bounds.Height<1080)throw new InvalidOperationException("1080p display required");
            form.FormBorderStyle=FormBorderStyle.None;form.StartPosition=FormStartPosition.Manual;
            form.Bounds=new Rectangle(bounds.Left+(bounds.Width-1920)/2,bounds.Top+(bounds.Height-1080)/2,1920,1080);
            headline.Visible=stats.Visible=false;
            Console.WriteLine("1080p fullscreen test · N next, Esc exit");
        }
        form.FormClosing+=(_,e)=>{quit=true;e.Cancel=true;};
        form.KeyDown+=(_,e)=>{if(e.KeyCode==Keys.Escape)quit=true;if(e.KeyCode==Keys.N)skip=true;};
        var gpu=((string[])Run(T("PlaybackAdapters"),"Names")).First(n=>n.StartsWith("NVIDIA"));
        var settings=T("DesktopAppearance").GetProperty("Current",All).GetValue(null);
        settings.GetType().GetProperty("PlaybackAdapter",All).SetValue(settings,gpu);
        foreach(var (name,value) in new (string,object)[]{("RtxFgLite",true),("RtxSrModel",4),("RtxNrModel",2),("RtxOutput",1),("RtxStride",1),("RtxDenoise",1),("RtxDeband",true),("DlssQuality",true),("PredictMotion",true)})
            settings.GetType().GetProperty(name,All).SetValue(settings,value);
        Console.WriteLine("GPU "+gpu);
        if(FullHd){
            settings.GetType().GetProperty("RtxOutput",All).SetValue(settings,2);
            settings.GetType().GetProperty("RtxProfile",All).SetValue(settings,1);
        }
        if(Fast)
            settings.GetType().GetProperty("DlssQuality",All).SetValue(settings,false);
        var task=(Task)Run(T("VideoRtx"),"Probe",CancellationToken.None);
        task.GetAwaiter().GetResult();
        var support=Read(task,"Result");
        Console.WriteLine(Read(support,"Detail"));
        if(FullHd && !(bool)Read(support,"Nr")){
            Console.WriteLine("Retry full capability probe before opening TV");
            Thread.Sleep(1500);
            task=(Task)Run(T("VideoRtx"),"Probe",CancellationToken.None);
            task.GetAwaiter().GetResult();
            support=Read(task,"Result");
            Console.WriteLine(Read(support,"Detail"));
            if(!(bool)Read(support,"Nr"))return 4;
        }
        form.Show();form.Activate();form.BringToFront();
        int errors=0;
        foreach(string source in args){
            if(quit)break;
            try{Show(source,support);}catch(Exception e){Console.WriteLine("ERROR "+e.GetBaseException());errors++;}
        }
        return errors;
    }
}