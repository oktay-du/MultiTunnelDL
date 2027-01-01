// Standalone .NET Windows Desktop check. Run with the desktop binaries inside
// an offline Windows Sandbox or explicitly isolated local graphics test. No application startup or network.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using MultiTunnelDL.Core;

internal static class PlaybackEnhancementOffline
{
    const BindingFlags All=BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Instance|BindingFlags.Static;
    static Type T(string name)=>Assembly.LoadFile(Path.Combine(Environment.GetEnvironmentVariable("MTDL_TEST_BUILD")??AppContext.BaseDirectory,"MultiTunnelDL.dll")).GetType(name,true);
    static object Run(object obj,string name,params object[] args)=>(obj as Type??obj.GetType()).GetMethod(name,All).Invoke(obj is Type?null:obj,args);
    static object Read(object obj,string name)=>obj.GetType().GetProperty(name,All).GetValue(obj);
    static void Check(bool ok,string reason){if(!ok)throw new InvalidDataException(reason);}
    static VisionFrame Pixels(Bitmap b)=>(VisionFrame)Run(T("VisionWindow"),"FromBitmap",b);
    static void Tiles()
    {
        using var b=new Bitmap(1031,773,PixelFormat.Format32bppArgb);
        var random=new Random(822);
        var buf=new byte[b.Width*b.Height*4];
        random.NextBytes(buf);
        var data=b.LockBits(new Rectangle(Point.Empty,b.Size),ImageLockMode.WriteOnly,b.PixelFormat);
        Marshal.Copy(buf,0,data.Scan0,buf.Length);
        b.UnlockBits(data);
        var reference=LocalVision.Enhance(Pixels(b),"cpu",CancellationToken.None).Frame;
        var task=(Task<(Bitmap,string)>)Run(T("Artwork"),"Enlarge",b,"cpu",CancellationToken.None);
        var (result,description)=task.GetAwaiter().GetResult();
        using(result)
        {
            var actual=Pixels(result);
            Check(actual.Width==2062 && actual.Height==1546,"Tiled size");
            Check(actual.Bgra.SequenceEqual(reference.Bgra),"Tiled pixel mismatch");
            Console.WriteLine("PASS "+description+" tiled = untiled BGRA");
        }
        var cancelled=(Task)Run(T("Artwork"),"Enlarge",b,"cpu",new CancellationToken(true));
        Check(cancelled.IsCanceled,"Cancellation ignored");
        using var large=new Bitmap(3840,2160,PixelFormat.Format32bppArgb);
        var task4k=(Task<(Bitmap,string)>)Run(T("Artwork"),"Enlarge",large,"cpu",CancellationToken.None);
        var (full,info)=task4k.GetAwaiter().GetResult();
        using(full)Check(full.Width==7680 && full.Height==4320,"Downsampled 4K");
        Console.WriteLine("PASS "+info+" and cancel");
    }

    static void MakeClip(string path,int width,int height)
    {
        using var stream=new FileStream(path,FileMode.CreateNew,FileAccess.Write);
        stream.Write(Encoding.ASCII.GetBytes($"YUV4MPEG2 W{width} H{height} F2:1 Ip A1:1 C420jpeg\n"));
        var data=new byte[width*height*3/2];
        Array.Fill(data,(byte)128);
        for(int i=0;i<width*height;i++)
            data[i]=(byte)(45+(((i%(width/2))/4+(i/width)/7)%3)*32+(i%(width/2))%9+
                (((i%(width/2))/24+(i/width)/36)%3)*45);
        for(int i=0;i<4;i++){stream.Write(Encoding.ASCII.GetBytes("FRAME\n"));stream.Write(data);}
    }

    [DllImport("libmpv-2.dll",CallingConvention=CallingConvention.Cdecl)] static extern IntPtr mpv_create_client(IntPtr handle,string name);
    [DllImport("libmpv-2.dll",CallingConvention=CallingConvention.Cdecl)] static extern int mpv_request_log_messages(IntPtr handle,string level);
    [DllImport("libmpv-2.dll",CallingConvention=CallingConvention.Cdecl)] static extern IntPtr mpv_wait_event(IntPtr handle,double timeout);
    [DllImport("libmpv-2.dll",CallingConvention=CallingConvention.Cdecl)] static extern void mpv_destroy(IntPtr handle);
    sealed class Diagnostics:IDisposable
    {
        readonly IntPtr handle;
        readonly HashSet<string> seen=new();
        internal Diagnostics(object p)
        {
            handle=mpv_create_client((IntPtr)p.GetType().GetField("handle",All).GetValue(p),"offline");
            mpv_request_log_messages(handle,"debug");
        }
        internal void Drain()
        {
            for(int i=0;i<512;i++)
            {
                var msg=mpv_wait_event(handle,0);
                int kind=Marshal.ReadInt32(msg);
                if(kind==0)return;
                if(kind!=2)continue;
                var data=Marshal.ReadIntPtr(msg,16);
                string line=Marshal.PtrToStringUTF8(Marshal.ReadIntPtr(data,16)).Trim();
                var prefix=Marshal.PtrToStringUTF8(Marshal.ReadIntPtr(data));
                int level=Marshal.ReadInt32(data,24);
                if(level>30 && !line.Contains("MTDL") && !line.Contains("enabled.") && !line.Contains("Using device") && !line.Contains("adapter") &&
                    !line.Contains("Device ID") && !line.Contains("D3D11") && !line.Contains("GPU") && !line.Contains("device") &&
                    !line.Contains("Vendor") && !line.Contains("Radeon") && !line.Contains("RTX") && !line.Contains("Intel"))continue;
                if(seen.Count<30 && seen.Add(line))Console.WriteLine($"{level} {prefix} {line[..Math.Min(170,line.Length)]}");
            }
        }
        public void Dispose()=>mpv_destroy(handle);
    }
    static string ClipPath()
    {
        string path=Path.Combine(Path.GetTempPath(),"wand-"+Guid.NewGuid().ToString("N")+".y4m");
        clips.Add(path);
        return path;
    }
    static List<string> clips=new();
    static void Visual()
    {
        var t=T("EnhancementWand").GetNestedType("WandLayer",BindingFlags.NonPublic);
        Bitmap Glyph(bool open,bool on)=>(Bitmap)Run(t,"PaintGlyph",48,open,on,false,-1,true,true,on,false);
        using var off=Glyph(false,false);
        using var active=Glyph(false,true);
        using var expanded=Glyph(true,true);
        double sum(Bitmap b)=>Enumerable.Range(0,48*48).Sum(i=>(double)b.GetPixel(i%48,i/48).A);
        Check(off.GetPixel(0,0).A<=2 && sum(off)*1.5<sum(active),"Layer opacity");
        using var canvas=new Bitmap(456,205);
        using(var g=Graphics.FromImage(canvas))
        {
            using var gradient=new System.Drawing.Drawing2D.LinearGradientBrush(new Point(0,0),new Point(456,205),
                Color.FromArgb(21,29,44),Color.FromArgb(74,86,103));
            g.FillRectangle(gradient,0,0,456,205);
            using var face=new Font("Segoe UI",13,FontStyle.Regular,GraphicsUnit.Pixel);
            using var style=new StringFormat{Alignment=StringAlignment.Center};
            void Col(int x,Bitmap img,string label)
            {
                g.DrawImageUnscaled(img,x-24,86-img.Height/2);
                g.DrawString(label,face,Brushes.WhiteSmoke,x,169,style);
            }
            Col(76,off,"Off");Col(228,active,"Active");Col(380,expanded,"Operation");
        }
        canvas.Save(Path.Combine(Environment.GetEnvironmentVariable("MTDL_TEST_OUTPUT"),"wand-glyph.png"),ImageFormat.Png);
        Console.WriteLine("PASS glyph compositing");
    }
    static void Nvidia()
    {
        var path=ClipPath();
        bool hd=Environment.GetCommandLineArgs().Contains("hd");
        int w=hd?1280:640,h=hd?720:360;
        using(var file=new FileStream(path,FileMode.CreateNew,FileAccess.Write))
        {
            file.Write(Encoding.ASCII.GetBytes($"YUV4MPEG2 W{w} H{h} F25:1 Ip A1:1 C420jpeg\n"));
            var yuv=new byte[w*h*3/2];
            Array.Fill(yuv,(byte)128);
            Array.Fill(yuv,(byte)94,w*h,w*h/4);
            Array.Fill(yuv,(byte)146,w*h*5/4,w*h/4);
            for(int k=0;k<(hd?93:158);k++)
            {
                for(int y=0;y<h;y++)
                for(int x=0;x<w;x++)
                    yuv[y*w+x]=(byte)(50+((x+1600-k*6)%17)*7+(y%25)+((x+1600-k*6)/29)%2*24);
                file.Write("FRAME\n"u8);file.Write(yuv);
            }
        }
        using var form=new Form{ShowInTaskbar=false,StartPosition=FormStartPosition.Manual,Location=new Point(-6100,-2600),ClientSize=new Size(960,540)};
        var target=new Panel{Dock=DockStyle.Fill};
        form.Controls.Add(target);form.Show();Application.DoEvents();
        using var p=(IDisposable)Activator.CreateInstance(T("TheaterPlayer"),All,null,new object[]{target.Handle,path,null,false,true},null);
        using var trace=new Diagnostics(p);
        void Spin(int ms){
            var end=Environment.TickCount64+ms;
            while(Environment.TickCount64<end){Application.DoEvents();trace.Drain();Run(p,"Pump");Thread.Sleep(9);}
        }
        Run(p,"Move",0,false);
        for(int n=0;n<100 && !(bool)Read(p,"HasVideo");n++)Spin(75);
        Spin(350);
        using var bar=new FlowLayoutPanel();
        using var wand=(Control)Activator.CreateInstance(T("EnhancementWand"),All,null,
            new object[]{target,bar,(Action<string>)(text=>Console.WriteLine("UI "+text)),null,null},null);
        Run(wand,"Bind",p);
        Run(wand,"UpdateState",true,false,false);
        Run(wand,"CheckRtx");
        for(int n=0;n<320 && Read(p,"RtxSupport")==null;n++)Spin(100);
        object status=Read(p,"RtxSupport");
        Check(status!=null && (bool)Read(status,"Sr") && (bool)Read(status,"Fg"),"NGX not ready");
        Console.WriteLine("Direct "+Read(status,"Detail"));
        var actions=(ContextMenuStrip)wand.GetType().GetField("menu",All).GetValue(wand);
        actions.Close();
        Console.WriteLine("PASS wand NVIDIA probe");
        Run(p,"SetTiming",127,-80);
        var prefs=new AiPreferences(true,false){EnhanceVideo=true};
        if(Environment.GetCommandLineArgs().Contains("models")){
            var selected=T("DesktopAppearance").GetProperty("Current",All).GetValue(null);
            selected.GetType().GetProperty("RtxNrModel",All).SetValue(selected,2);
            selected.GetType().GetProperty("RtxSrModel",All).SetValue(selected,4);
            selected.GetType().GetProperty("RtxFgLite",All).SetValue(selected,true);
        }
        bool requireNr=Environment.GetCommandLineArgs().Contains("nr");
        if(requireNr)Check((bool)Read(status,"Nr"),"Community NR probe failed");
        string[] modes=hd?new[]{"DlssFg","Dlss"}:new[]{"Dlss","DlssFg"};
        if(Environment.GetCommandLineArgs().Contains("onlynr"))modes=Array.Empty<string>();
        if(requireNr)modes=modes.Concat(new[]{"DlssNr","AllRtx"}).ToArray();
        if(Environment.GetCommandLineArgs().Contains("combo"))modes=new[]{"AllRtx"};
        foreach(string mode in modes)
        {
            Run(p,"Move",0,false);Spin(300);
            using var before=(Bitmap)Run(p,"Snapshot",true);
            var effect=mode=="AllRtx"?Enum.ToObject(T("VideoEffect"),176):Enum.Parse(T("VideoEffect"),mode);
            string label=(string)Run(T("TheaterPlayer"),"EffectName",effect);
            Run(wand,"MenuOptions");Application.DoEvents();
            var group=(ToolStripMenuItem)actions.Items["NvidiaEffects"];
            Check(group.DropDownItems["RtxTuning"] is ToolStripMenuItem { Enabled:true },"Missing RTX tuning menu");
            var item=group.DropDownItems.OfType<ToolStripMenuItem>().Single(i=>i.Text==label);
            Check(item.Enabled,"Unavailable menu "+label);
            item.PerformClick();actions.Close();
            Check((bool)Read(p,"RtxBound"),"Missing NVIDIA binding");
            var backend=p.GetType().GetField("rtx",All).GetValue(p);
            object F(string name)=>backend.GetType().GetField(name,All).GetValue(backend);
            var warm=System.Diagnostics.Stopwatch.StartNew();
            for(int i=0;i<480 && !(bool)F("Ready") && !(bool)F("Failed");i++)Spin(110);
            Console.WriteLine($"Ready {mode} after {warm.ElapsedMilliseconds} ms · {F("Status")}");
            Check((bool)F("Ready") && !(bool)F("Failed"),"No first frame "+mode);
            Console.WriteLine("Worker "+F("Status"));
            Spin(300);
            if(mode=="AllRtx")
            {
                Check(Convert.ToInt32(Read(p,"Effect"))==176,"Missing stage");
                string route=(string)F("PathInfo");
                Check(route.Contains("→ FG") && route.Contains("Issued by 1280×720") && !route.Contains("3840"),"Wrong RTX pipeline "+route);
                Console.WriteLine("PASS bounded RTX pipeline "+Read(p,"RtxPath"));
                Run(wand,"MenuOptions");Application.DoEvents();
                var options=(ToolStripMenuItem)actions.Items["NvidiaEffects"];
                Check(options.DropDownItems.OfType<ToolStripMenuItem>().Count(i=>i.Checked)==4,"Missing check marks");
                var colors=actions.Items.OfType<ToolStripMenuItem>().Single(i=>i.Text.StartsWith("Bildfilter ·"));
                var mono=colors.DropDownItems.OfType<ToolStripMenuItem>().Single(i=>i.Text=="Black and white");
                Check(colors.Enabled,"No grading with RTX");
                int old=(int)F("Rendered");mono.PerformClick();actions.Close();
                for(int i=0;i<80 && (int)F("Rendered")==old;i++)Spin(50);
                Check((int)F("Rendered")>old,"Still not updated");
                using var after=(Bitmap)Run(p,"Snapshot",true);
                int lit=0,colored=0;
                for(int y=20;y<480;y+=12)
                for(int x=24;x<900;x+=16){
                    var rgb=after.GetPixel(x,y);
                    if(rgb.G>20)lit++;
                    if(Math.Abs(rgb.R-rgb.B)>4)colored++;
                }
                Console.WriteLine($"ALL grayscale lit={lit}, colored={colored}");
                Check(lit>300 && colored<30,"Wrong final filter");
                Console.WriteLine("PASS combined monochrome still");
            }
            Console.WriteLine("Worker at pause "+F("Status"));Run(p,"Resume");Spin(650);Console.WriteLine("Worker at play "+F("Status") + " pts "+Run(p,"Value","time-pos"));
            var notice=Run(p,"CheckEffects",prefs);
            Spin(1400);
            notice??=Run(p,"CheckEffects",prefs);
            Run(p,"Pause");Spin(180);
            if((bool)F("Failed"))Console.WriteLine("Processor stopped · "+F("Failure"));
            Console.WriteLine($"{mode} {Run(p,"EffectInfo")} {F("Rendered")} shown, {F("Generated")} generated, fallback={notice}, pos={Read(p,"Position")}, native delay {Run(p,"Number","audio-delay")}");
            if(hd && notice!=null && mode!="AllRtx" && mode!="DlssNr"){
                Check(!(bool)Read(p,"RtxBound") && (bool)Read(p,"Enhanced") && !((bool)Read(p,"Error")),"HD fallback");
                Console.WriteLine("HD fallback "+mode+" OK");
                Run(p,"Enhance",false,prefs,false);Spin(180);
                continue;
            }
            Check(notice==null && !(bool)F("Failed") && (int)F("Rendered")>15,"NVIDIA stream failed "+mode);
            if(mode=="DlssFg" || mode=="AllRtx")Check((int)F("Generated")>10,"Generated count");
            Check(Math.Abs((int)Read(p,"AudioMs")-127)<=1 && (int)Read(p,"CaptionMs")==-80,"Manual offset changed");
            if(mode=="AllRtx")
            {
                Run(wand,"HandleKey",new KeyEventArgs(Keys.Control|Keys.F8));
                Check(Convert.ToInt32(Read(p,"Effect"))==144,"Ctrl+F8 lost NR/SR");
                Run(wand,"MenuOptions");Application.DoEvents();
                var selected=(ToolStripMenuItem)actions.Items["NvidiaEffects"];
                var colorLabel=(string)Run(T("TheaterPlayer"),"EffectName",Enum.Parse(T("VideoEffect"),"Fsr"));
                selected.DropDownItems.OfType<ToolStripMenuItem>().Single(i=>i.Text==colorLabel).PerformClick();
                actions.Close();
                Check(Convert.ToInt32(Read(p,"Effect"))==384,"Switching to FSR lost NR or retained DLSS");
                Console.WriteLine("PASS independent RTX checkboxes and Ctrl+F8");
            }
            Run(wand,"Toggle");Spin(180);
            Check(!(bool)Read(p,"Enhanced") && !(bool)Read(p,"RtxBound") && Math.Abs((double)Run(p,"Number","audio-delay")-.127)<.002,"Delay not reset");
            Console.WriteLine("PASS "+mode+" playback and timing restore");
        }
    }

    static void Motion()
    {
        var path=ClipPath();
        const int w=320,h=180;
        using(var stream=new FileStream(path,FileMode.CreateNew,FileAccess.Write))
        {
            stream.Write(Encoding.ASCII.GetBytes("YUV4MPEG2 W320 H180 F25:1 Ip A1:1 C420jpeg\n"));
            var frame=new byte[w*h*3/2];
            Array.Fill(frame,(byte)128);
            for(int i=0;i<110;i++)
            {
                for(int y=0;y<h;y++)
                for(int x=0;x<w;x++)
                    frame[y*w+x]=(byte)(y<36?65+4*(i%22):55+((x+2*i)/9+y/11)%4*38+(x+y)%5);
                stream.Write(Encoding.ASCII.GetBytes("FRAME\n"));stream.Write(frame);
            }
        }
        using var form=new Form{ShowInTaskbar=false,StartPosition=FormStartPosition.Manual,Location=new Point(-6100,-2600),ClientSize=new Size(w,h)};
        var target=new Panel{Dock=DockStyle.Fill};
        form.Controls.Add(target);form.Show();Application.DoEvents();
        using var p=(IDisposable)Activator.CreateInstance(T("TheaterPlayer"),All,null,new object[]{target.Handle,path,null,false,true},null);
        using var trace=new Diagnostics(p);
        void Spin(int ms)
        {
            var end=Environment.TickCount64+ms;
            while(Environment.TickCount64<end)
            {
                Application.DoEvents();trace.Drain();Run(p,"Pump");Thread.Sleep(8);
            }
        }
        string V(string prop)=>(string)Run(p,"Value",prop);
        Run(p,"Move",0,false);
        for(int i=0;i<200 && !(bool)Read(p,"HasVideo");i++)Spin(80);
        Spin(400);
        var prefs=new AiPreferences(true,false){EnhanceVideo=true,VideoStrength=100};
        Run(p,"Enhance",true,prefs,false);
        Spin(320);
        using var first=(Bitmap)Run(p,"Snapshot",true);
        p.GetType().GetProperty("Neural",All).SetValue(p,true);
        Run(p,"Enhance",true,prefs,false);Spin(400);
        using var second=(Bitmap)Run(p,"Snapshot",true);
        int delta=0;
        for(int j=44;j<174;j+=2)for(int x=4;x<310;x+=2)
            if(Math.Abs(first.GetPixel(x,j).G-second.GetPixel(x,j).G)>1)delta++;
        Console.WriteLine($"Neural changed {delta} on {Read(p,"AdapterName")} · {Run(p,"CheckEffects",prefs)}");
        Check(delta>50,"Neural output unchanged");
        Console.WriteLine($"pre {Read(p,"Resolution")} {V("dwidth")}x{V("dheight")} {V("container-fps")}");
        Run(p,"ChooseEffect",Enum.Parse(T("VideoEffect"),"Motion"));
        Run(p,"Enhance",true,prefs,false);
        Spin(380);
        Run(p,"Resume");Spin(1030);Run(p,"Pause");Spin(150);
        Console.WriteLine($"frame pairs {V("vf")} input {Read(p,"Resolution")} output {V("video-out-params/w")}x{V("video-out-params/h")} DAR {V("video-out-params/aspect")} in {V("video-params/aspect")} available {Run(p,"SupportsEffect",Read(p,"Effect"))} rate {V("estimated-vf-fps")} {V("container-fps")}");
        Console.WriteLine($"motion {Run(p,"CheckEffects",prefs)} {Run(p,"MotionInfo")} {Run(p,"EffectInfo")}");
        var times=new List<double>();
        var luma=new List<int>();
        for(int i=0;i<7;i++)
        {
            Run(p,"CommandAsync",new object[]{new string[]{"frame-step"}});
            Spin(115);
            using var snap=(Bitmap)Run(p,"Snapshot",true);
            times.Add((double)Run(p,"Number","time-pos"));
            luma.Add(snap.GetPixel(180,19).G);
        }
        Console.WriteLine($"frame times {string.Join(", ",times)} · pixels {string.Join(", ",luma)}");
        Check((bool)Read(p,"MotionBound") && times.Zip(times.Skip(1),(a,b)=>b-a).Count(dt=>Math.Abs(dt-.020)<.002)>=4,"Missing 50 fps");
        Check(luma.Zip(luma.Skip(1),(a,b)=>b-a).Count(diff=>diff>=1 && diff<=4)>=4,"Missing distinct midpoints");
        Run(p,"Enhance",false,prefs,false);Spin(220);
        Check(!V("vf").Contains("lavfi"),"Frame mux remained on");
        Console.WriteLine("PASS frame interpolation");
    }
    static void Live()
    {
        var path=ClipPath();
        MakeClip(path,640,360);
        var stream=Activator.CreateInstance(typeof(AiPreferences).Assembly.GetType("MultiTunnelDL.Core.BroadcastSink",true),true);
        var video=(Stream)stream.GetType().GetField("Video",All).GetValue(stream);
        video.WriteAsync(File.ReadAllBytes(path)).AsTask().GetAwaiter().GetResult();
        Run(stream,"Complete");
        File.Delete(path);
        using var form=new Form{ShowInTaskbar=false,StartPosition=FormStartPosition.Manual,Location=new Point(-6100,-2600),ClientSize=new Size(660,440)};
        var container=new Panel{Dock=DockStyle.Fill};
        var target=new Panel{Dock=DockStyle.Fill};
        var bar=new FlowLayoutPanel{Dock=DockStyle.Bottom,Height=66};
        form.Controls.AddRange(new Control[]{container,bar});
        container.Controls.Add(target);
        form.Show();
        Application.DoEvents();
        using var p=(IDisposable)Activator.CreateInstance(T("TheaterPlayer"),All,null,new object[]{target.Handle,null,stream,false,true},null);
        using var trace=new Diagnostics(p);
        using var wand=(Control)Activator.CreateInstance(T("EnhancementWand"),All,null,
            new object[]{container,bar,(Action<string>)(text=>Console.WriteLine("UI "+text)),null,null},null);
        Run(wand,"Bind",p);
        Run(p,"Move",0,false);
        void Spin(int ms)
        {
            var end=Environment.TickCount64+ms;
            while(Environment.TickCount64<end)
            {
                Application.DoEvents();trace.Drain();Run(p,"Pump");
                if((bool)Read(p,"Ready"))Run(wand,"RefreshFrame");
                Thread.Sleep(12);
            }
        }
        for(int i=0;i<200 && !(bool)Read(p,"HasVideo") && !(bool)Read(p,"Stopped");i++)Spin(100);
        Spin(1100);
        Console.WriteLine($"Live input {Read(p,"Resolution")}, ready {Read(p,"Ready")}, error {Read(p,"Error")}");
        Check((bool)Read(p,"HasVideo"),"Live input not ready");
        void Press(Keys key)
        {
            var args=new KeyEventArgs(key);
            Check((bool)Run(wand,"HandleKey",args) && args.SuppressKeyPress,"Shortcut ignored");
            Spin(240);
        }
        Press(Keys.F8);
        Check((bool)Read(p,"Enhanced") && (bool)wand.GetType().GetField("active",All).GetValue(wand),"Wand inactive");
        Press(Keys.Shift|Keys.F8);
        Check((bool)Read(p,"Comparing"),"Live comparison off");
        Press(Keys.Shift|Keys.F8);
        Check(!(bool)Read(p,"Comparing"),"Live comparison stuck");
        var menu=(ContextMenuStrip)wand.GetType().GetField("menu",All).GetValue(wand);
        ToolStripMenuItem Menu(string text)
        {
            Run(wand,"MenuOptions");Application.DoEvents();
            return menu.Items.OfType<ToolStripMenuItem>().Single(x=>x.Text.StartsWith(text));
        }
        Check(!(bool)wand.GetType().GetField("layerBroken",All).GetValue(wand),"Layer failed");
        Run(wand,"MenuOptions");Application.DoEvents();
        var nvidia=(ToolStripMenuItem)menu.Items["NvidiaEffects"];
        Check(nvidia!=null && nvidia.Text.Contains("DLSS"),"Missing NVIDIA menu");
        Check(nvidia.DropDownItems[0].Enabled && !nvidia.DropDownItems[1].Enabled,"NGX before probe");
        menu.Close();
        var looks=Menu("Bildfilter");
        foreach(ToolStripMenuItem item in looks.DropDownItems)
        {
            item.PerformClick();Spin(180);
            Check((bool)Read(p,"Enhanced") && !((bool)p.GetType().GetField("shaderFailed",All).GetValue(p)),"Color shader failed");
        }
        menu.Close();
        var move=Menu("Magic Wand in the picture");
        move.PerformClick();menu.Close();Spin(150);
        Check(wand.Parent==bar,"Move to transport");
        Menu("Magic Wand in the picture").PerformClick();menu.Close();Spin(150);
        Check(wand.Parent==container,"Return to overlay");
        Press(Keys.F8);
        Check(!(bool)Read(p,"Enhanced"),"F8 off failed");
        Console.WriteLine("PASS live pipe, F8, Shift+F8, color options, placement");
    }

    static void Video(int w,int h,bool small=false)
    {
        string path=ClipPath();
        MakeClip(path,w,h);
        using var form=new Form{ShowInTaskbar=false,StartPosition=FormStartPosition.Manual,Location=new Point(-6100,-2600),ClientSize=new Size(640,360)};
        var target=new Panel{Size=w>1920 && !small?new Size(w,h):form.ClientSize};
        form.Controls.Add(target);
        form.Show();
        Application.DoEvents();
        using var p=(IDisposable)Activator.CreateInstance(T("TheaterPlayer"),All,null,new object[]{target.Handle,path,null,false,true},null);
        using var trace=new Diagnostics(p);
        void Wait(int ms)
        {
            long until=Environment.TickCount64+ms;
            while(Environment.TickCount64<until){Application.DoEvents();trace.Drain();Run(p,"Pump");Thread.Sleep(15);}
        }
        string Value(string prop)=>(string)Run(p,"Value",prop);
        Run(p,"Move",0,false);
        for(int i=0;i<80 && !(bool)Read(p,"HasVideo") && !(bool)Read(p,"Stopped");i++)Wait(100);
        Wait(500);
        Console.WriteLine($"Source {Read(p,"Resolution")} · {Read(p,"AdapterName")} · {Value("current-vo")} · {Read(p,"DisplayInfo")} · error {Read(p,"Error")}");
        Check((bool)Read(p,"HasVideo"),"Video not ready");
        var prefs=new AiPreferences(true,false){EnhanceVideo=true,VideoStrength=100,VideoDenoise=true};
        Bitmap Capture()=>(Bitmap)Run(p,"Snapshot",true);
        using var baseline=Capture();
        Run(p,"Enhance",true,prefs,true);
        Wait(850);
        var notice=Run(p,"CheckEffects",prefs);
        Console.WriteLine($"{Run(p,"FilterInfo")} · {Run(p,"EffectInfo")} · {notice} · passes {Value("vo-passes/fresh/count")}");
        Check((bool)Read(p,"Comparing") && (bool)Read(p,"Enhanced"),"Comparison inactive");
        using var split=Capture();
        Check(baseline.Size==split.Size,"Window size");
        int left=0,right=0,halves=0,originalHalves=0;
        for(int y=8;y<split.Height-8;y+=3)
        for(int x=8;x<split.Width/2-8;x+=2)
        {
            int diff(int pos)=>Math.Abs(baseline.GetPixel(pos,y).G-split.GetPixel(pos,y).G);
            if(Math.Abs(baseline.GetPixel(x,y).G-baseline.GetPixel(x+split.Width/2,y).G)>2)originalHalves++;
            if(Math.Abs(split.GetPixel(x,y).G-split.GetPixel(x+split.Width/2,y).G)>2)halves++;
            if(diff(x)>2)left++;
            if(diff(split.Width-1-x)>2)right++;
        }
        Console.WriteLine($"Pixels changed (left,right) {left},{right} at {split.Size}");
        Console.WriteLine($"Difference between identical panels before/after {originalHalves}, {halves}");
        Console.WriteLine($"split row {split.GetPixel(split.Width/2,55)}");
        Check(halves>originalHalves+30 && right>30,"No visible filter on the right");
        var effect=Enum.Parse(T("VideoEffect"),"Native");
        Run(p,"ChooseEffect",effect);
        Run(p,"Enhance",true,prefs with{VideoSmooth=true},false);
        Wait(560);
        Check(!(bool)Read(p,"Comparing") && Value("video-sync")=="display-resample","Motion sync");
        Run(p,"Enhance",true,prefs with{VideoLight=true},true);
        Wait(200);
        Check(!(bool)Read(p,"CanCompare") && Value("video-sync")=="audio","Load reduction");
        if(w==320)
        {
            var vsr=Enum.Parse(T("VideoEffect"),(string)Read(p,"AdapterName")=="NVIDIA"?"NvidiaVsr":"IntelVsr");
            if((bool)Run(p,"SupportsEffect",vsr))
            {
                Run(p,"ChooseEffect",vsr);
                Run(p,"Enhance",true,prefs,false);
                Run(p,"Resume");
                for(int i=0;i<9;i++){Wait(110);Run(p,"CheckEffects",prefs);}
                Run(p,"Pause");
                Console.WriteLine($"VSR: {Run(p,"EffectInfo")} {Value("video-out-params/w")}x{Value("video-out-params/h")}");
                var failure=p.GetType().GetField("processorFailed",All);
                if(Read(p,"Effect").Equals(vsr))
                {
                    Check(Value("video-out-params/w")=="640" && Value("video-out-params/h")=="360","VSR dimensions");
                    failure.SetValue(p,true);
                    Check(Run(p,"CheckEffects",prefs)!=null,"Processor failure ignored");
                    Wait(300);
                    Check((bool)Read(p,"Enhanced") && Read(p,"Effect").Equals(effect) && !Value("vf").Contains("d3d11vpp"),"Processor fallback");
                    Console.WriteLine("PASS simulated driver rejection, detail filter retained");
                }
                var hdr=Enum.Parse(T("VideoEffect"),"NvidiaHdr");
                if((bool)Run(p,"SupportsEffect",hdr))
                {
                    Run(p,"ChooseEffect",hdr);
                    Run(p,"Enhance",true,prefs,false);
                    Run(p,"Resume");
                    for(int i=0;i<8;i++){Wait(90);Run(p,"CheckEffects",prefs);}
                    Run(p,"Pause");
                    Console.WriteLine($"HDR: {Run(p,"EffectInfo")} · {Value("video-params/gamma")} → {Value("video-out-params/gamma")}");
                }
            }
        }
        Run(p,"Enhance",false,prefs,false);
        Wait(400);
        Check(!(bool)Read(p,"Enhanced") && Value("glsl-shaders")=="" && Value("interpolation")=="no","Disable");
        using var restored=Capture();
        int changed=0;
        for(int y=10;y<restored.Height-10;y+=7)
        for(int x=10;x<restored.Width-10;x+=7)
            if(Math.Abs(baseline.GetPixel(x,y).G-restored.GetPixel(x,y).G)>2)changed++;
        Check(changed==0,"Original not restored");
        Console.WriteLine("PASS video "+w+" compare, sync, low load, off");
        Run(p,"Enhance",true,prefs,false);
        p.GetType().GetField("shaderFailed",All).SetValue(p,true);
        Check(Run(p,"CheckEffects",prefs)!=null && !(bool)Read(p,"Enhanced") && Value("glsl-shaders")=="","Shader fallback");
        Console.WriteLine("PASS simulated shader rejection, original restored");
        form.Hide();
    }
    [STAThread] static int Main(string[] args)
    {
        var data=Environment.GetEnvironmentVariable("MULTITUNNELDL_DATA");
        bool host=args.Contains("local-gpu") && data==Environment.GetEnvironmentVariable("MTDL_TEST_OUTPUT")
                    && Path.GetFileName(data)=="MTDL-Sandbox-Results" && !File.Exists(Path.Combine(data,"ai-privacy.json"));
        if(!host && (Environment.UserName!="WDAGUtilityAccount" || data!=Path.GetTempPath().TrimEnd('\\')))return 3;
        if(host && !Path.GetFullPath(AiPreferencesPath()).Equals(Path.Combine(data,"ai-privacy.json"),StringComparison.OrdinalIgnoreCase))return 4;
        try{return RunTests(args);}
        finally{
            Thread.Sleep(500);
            foreach(var path in clips)try{File.Delete(path);}catch(IOException){}
            if(host)File.Delete(Path.Combine(data,"ai-privacy.json"));
        }
    }
    static string AiPreferencesPath()=>(string)typeof(AiPreferences).GetProperty("PolicyFile",All).GetValue(null);
    static int RunTests(string[] args)
    {
        int failed=0;
        void Test(Action run)
        {
            try{run();}catch(Exception e){Console.WriteLine("FAIL "+e.GetBaseException());failed++;}
        }
        if(args.Contains("local-gpu")){Test(Visual);Test(Nvidia);if(args.Contains("ngx") || args.Contains("hd"))return failed;}
        if(args.Contains("live")){Test(Live);return failed;}
        bool fast=args.Contains("motion");
        if(!fast && !args.Contains("video"))Test(Tiles);
        Console.WriteLine("Adapters: "+string.Join(", ",(string[])Run(T("PlaybackAdapters"),"Names")));
        if(!fast)Test(()=>Video(320,180));
        var nvidia=((string[])Run(T("PlaybackAdapters"),"Names")).FirstOrDefault(s=>s.StartsWith("NVIDIA"));
        if(nvidia!=null)
        {
            var current=T("DesktopAppearance").GetProperty("Current",All).GetValue(null);
            current.GetType().GetProperty("PlaybackAdapter",All).SetValue(current,nvidia);
            if(!fast)Test(()=>Video(320,180));
        }
        Test(Motion);
        if(fast)return failed;
        Test(()=>Video(3840,2160,true));
        Test(()=>Video(3840,2160));
        Test(Live);
        return failed;
    }
}
