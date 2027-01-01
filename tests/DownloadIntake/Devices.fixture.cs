// Interactive, disconnected Windows Sandbox only. Real WinForms buttons, virtual contacts.
// No global drivers, XInput polling, changed system preferences or host interaction.
using System;
using System.Diagnostics;
using System.ComponentModel;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using MultiTunnelDL.Core;

internal static class DeviceChecks
{
    const BindingFlags Instance=BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Instance;
    const BindingFlags Static=BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Static;
    [StructLayout(LayoutKind.Sequential)]
    struct PointerInfo
    {
        internal uint type,id,frame,flags;
        internal IntPtr device,window;
        internal Point pixel,himetric,pixelRaw,hiRaw;
        internal uint time,history;
        internal int data;
        internal uint keys;
        internal ulong performance;
        internal uint change;
    }
    // POINTER_TYPE_INFO on AMD64. No contact, pressure or orientation masks are specified.
    [StructLayout(LayoutKind.Explicit,Size=152)]
    struct Contact
    {
        [FieldOffset(0)] internal uint type;
        [FieldOffset(8)] internal PointerInfo pointer;
        [FieldOffset(108)] internal uint mask;
        [FieldOffset(112)] internal int left;
        [FieldOffset(116)] internal int top;
        [FieldOffset(120)] internal int right;
        [FieldOffset(124)] internal int bottom;
        [FieldOffset(144)] internal uint orientation;
        [FieldOffset(148)] internal uint pressure;
    }
    [DllImport("user32.dll",SetLastError=true)] static extern IntPtr CreateSyntheticPointerDevice(uint type,uint count,uint feedback);
    [DllImport("user32.dll",SetLastError=true)] static extern bool InjectSyntheticPointerInput(IntPtr device,ref Contact point,uint count);
    [DllImport("user32.dll")] static extern void DestroySyntheticPointerDevice(IntPtr device);
    [DllImport("user32.dll")] static extern IntPtr WindowFromPoint(Point point);
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern void mouse_event(uint flags,uint x,uint y,uint data,IntPtr info);
    [DllImport("user32.dll")] static extern int GetSystemMetrics(int index);
    static void Need(bool ok,string message){if(!ok)throw new Exception(message);}
    static void Wait(int ms){
        long until=Environment.TickCount64+ms;
        do{Application.DoEvents();Thread.Sleep(10);}while(Environment.TickCount64<until);
    }
    sealed class PointerMessages : IMessageFilter{
        public bool PreFilterMessage(ref Message msg){
            if(msg.Msg is 0x201 or 0x202 or 0x246 or 0x247 or 0x240)
                Console.WriteLine("event "+msg.Msg.ToString("X")+" target="+Control.FromHandle(msg.HWnd)?.Name+" flags="+msg.WParam.ToString("X"));
            return false;
        }
    }
    static void Tap(Form f,Control button,uint kind){
        Need(button.Enabled && button.Visible && button.FindForm()==f && button is Button or CheckBox,"button "+button.Name);
        var position=button.PointToScreen(new Point(button.Width/2,button.Height/2));
        Need(GetForegroundWindow()==f.Handle && WindowFromPoint(position)==button.Handle,"not visible "+button.Name);
        var device=CreateSyntheticPointerDevice(kind,1,3);
        if(device==IntPtr.Zero)throw new Win32Exception(Marshal.GetLastWin32Error());
        try{
            var item=new Contact{type=kind,pointer=new PointerInfo{type=kind,id=1,pixel=position}};
            Console.WriteLine("tap "+kind+" target="+button.Name+" center="+position);
            if(kind==2){
                item.mask=7;
                item.left=position.X-2;item.right=position.X+2;
                item.top=position.Y-2;item.bottom=position.Y+2;
                item.orientation=90;item.pressure=500;
            }
            void Send(uint flags){
                item.pointer.flags=flags;
                if(!InjectSyntheticPointerInput(device,ref item,1))throw new Win32Exception(Marshal.GetLastWin32Error(),"contact "+kind+" flags "+flags);
                Wait(65);
            }
            if(kind==3)Send(0x20002);
            Need(GetForegroundWindow()==f.Handle && WindowFromPoint(position)==button.Handle,"covered button");
            Send(0x10006);Send(0x20006);Send(kind==3?0x40002u:0x40000u);
            Wait(360);
        }finally{DestroySyntheticPointerDevice(device);}
        Wait(460);
    }
    [StructLayout(LayoutKind.Sequential)]
    struct Bounds {public int Left,Top,Right,Bottom;}
    [DllImport("user32.dll",EntryPoint="SendMessageW")]
    static extern IntPtr ScaleMessage(IntPtr ownWindow,int message,IntPtr dpi,ref Bounds bounds);
    static void CheckMonitors(Assembly asm)
    {
        Need(Application.HighDpiMode==HighDpiMode.PerMonitorV2,"desktop initializer must enable individual monitor scaling");
        Console.WriteLine($"desktop mode={Application.HighDpiMode}, real guest monitors={Screen.AllScreens.Length}");
        foreach(string name in new[]{"InputCheckWindow","SessionOptionsWindow","SessionLoginWindow"}){
            using var form=(Form)Activator.CreateInstance(asm.GetType(name,true),Instance,null,
                name=="SessionLoginWindow"?new object[]{false}:Array.Empty<object>(),null);
            var work=Screen.PrimaryScreen.WorkingArea;
            form.StartPosition=FormStartPosition.Manual;
            form.Bounds=new Rectangle(work.Right-55,work.Bottom-35,556,408);
            form.TopMost=true;form.Show();form.Activate();Wait(350);
            string id=name switch{"SessionOptionsWindow"=>"enableBossMode","SessionLoginWindow"=>"sessionVerify",_=>"inputTry"};
            var focus=form.Controls.Find(id,true).Single();
            Need(focus.Focus(),name+" focus");Wait(140);
            int initial=form.DeviceDpi;
            var minimum=form.MinimumSize;
            int calls=0,changes=0;
            form.DpiChanged+=(_,_)=>calls++;
            foreach(int next in new[]{96,144,192,120,initial}){
                if(next==form.DeviceDpi)continue;
                int before=form.DeviceDpi;
                var rect=new Bounds{Left=work.Right-45,Top=work.Bottom-25,
                    Right=work.Right-45+554*next/96,Bottom=work.Bottom-25+408*next/96};
                Need(form.Visible && !form.InvokeRequired && Form.FromHandle(form.Handle)==form,"own test form only");
                // Simulate a per-window scale transition. No display settings are changed.
                ScaleMessage(form.Handle,0x2e0,(IntPtr)((next<<16)|next),ref rect);
                Wait(210);
                changes++;
                Console.WriteLine($"{name} simulated {before}->{next} observed={form.DeviceDpi} bounds={form.Bounds} focus={focus.ContainsFocus} events={calls}");
                Need(form.DeviceDpi==next && calls==changes,name+" DPI notification");
                Need(work.Contains(form.Bounds) && focus.ContainsFocus,name+" placement or focus lost");
                var visible=focus.RectangleToScreen(focus.ClientRectangle);
                var viewport=form.Controls.Find("readingViewport",true).Single();
                Need(viewport.RectangleToScreen(viewport.ClientRectangle).Contains(visible),name+" focused control clipped "+visible);
                if(name=="InputCheckWindow"){
                    var text=form.Controls.Find("inputDisplay",true).Single().Text;
                    Need(text.Contains(next+" DPI") && text.Contains("Monitorwechsel 0") &&
                      text.Contains("Skalierungswechsel "+changes+"."),"display counts "+text);
                }
            }
            Need(form.DeviceDpi==initial && form.MinimumSize==minimum,"return to original scale "+name);
            form.Close();
            Console.WriteLine("PASS simulated display transitions, focus, work area and restore "+name);
        }
    }

    [STAThread] static int Main()
    {
        try{
            Need(Environment.UserName=="WDAGUtilityAccount" && Environment.GetEnvironmentVariable("MTDL_UIA_ISOLATED")=="1" &&
                Environment.CurrentDirectory.Equals(@"C:\mt\dist\Windows",StringComparison.OrdinalIgnoreCase) &&
                Environment.GetEnvironmentVariable("MULTITUNNELDL_DATA")==@"C:\mt\UiData" && Directory.Exists(@"C:\LabOut") &&
                Directory.Exists(@"C:\Tests") && IntPtr.Size==8 && Marshal.SizeOf<PointerInfo>()==96,"sandbox");
            bool monitors=Environment.GetEnvironmentVariable("MTDL_DISPLAY_CHECK")=="monitors";
            if(monitors)Assembly.LoadFrom("MultiTunnelDL.dll").GetType("ApplicationConfiguration",true).GetMethod("Initialize",Static).Invoke(null,null);
            else Need(Application.SetHighDpiMode(HighDpiMode.SystemAware),"system-aware coordinates");
            Console.OutputEncoding=new System.Text.UTF8Encoding(false);
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
            Control.CheckForIllegalCrossThreadCalls=true;
            OfflineTestGuard.Seal();
            using var owner=Storage.TryOwn();
            LocalUsers.InitializeStandard();
            new AiPreferences(true,true).Save();
            var asm=Assembly.LoadFrom("MultiTunnelDL.dll");
            if(monitors){CheckMonitors(asm);OfflineTestGuard.Verify();return 0;}
            var placement=asm.GetType("DesktopPlacement",true).GetMethod("Within",Static);
            int digitizer=GetSystemMetrics(94);
            Console.WriteLine($"Guest screens={Screen.AllScreens.Length} digitizerReady={(digitizer&128)!=0} touch={(digitizer&3)!=0} pen={(digitizer&12)!=0} contacts={GetSystemMetrics(95)}");
            var resize=asm.GetType("DesktopPlacement",true).GetMethod("LimitFor",Static);
            int changes=0;
            foreach(int from in new[]{96,120,144,168,192,240})
            foreach(int to in new[]{96,120,144,168,192,240})
            foreach(Size monitor in new[]{new Size(480,320),new Size(1024,720),new Size(3840,2160)}){
                var minimum=new Size(640*from/96,440*from/96);
                var next=(Size)resize.Invoke(null,[minimum,from,to,monitor]);
                Need(next.Width==Math.Min(640*to/96,monitor.Width) && next.Height==Math.Min(440*to/96,monitor.Height),"scaled minimum");
                var home=(Size)resize.Invoke(null,[minimum,from,from,new Size(3840,2160)]);
                Need(home==minimum,"return from smaller screen");
                changes++;
            }
            Console.WriteLine("PASS "+changes+" minimum sizes, 100 to 250 percent and back");
            int fits=0;
            foreach(var area in new[]{new Rectangle(-1920,-200,1920,1040),new Rectangle(48,0,705,490),
                new Rectangle(80,-1080,1920,1036),new Rectangle(42,54,1120,550)})
            foreach(int dpi in new[]{96,120,144,192})
            foreach(var origin in new[]{new Point(20,20),new Point(-3999,10),new Point(1920,-1142),new Point(3330,90)}){
                var before=new Rectangle(origin,new Size(810*dpi/96,550*dpi/96));
                var after=(Rectangle)placement.Invoke(null,[before,area]);
                Need(area.Contains(after) && after.Width==Math.Min(before.Width,area.Width) &&
                    after.Height==Math.Min(before.Height,area.Height) && (!area.Contains(before)||before==after) &&
                    (Rectangle)placement.Invoke(null,[after,area])==after,"screen geometry");
                fits++;
            }
            Console.WriteLine("PASS "+fits+" placement cases including screens left/above and simulated scaling");
            var controller=asm.GetType("ControllerNavigation",true);
            var dispatch=controller.GetMethod("Dispatch",Static);
            var edge=controller.GetMethod("Edge",Static);
            using var f=(Form)Activator.CreateInstance(asm.GetType("TorrentFilesWindow",true),Instance,null,
                [new TorrentFileList("fixture",[new(0,"Erster/Plan.txt",115),new(2,"Zweiter/Plan.txt",450)]),new[]{0,2}],null);
            Control Find(string name)=>f.Controls.Find(name,true).Single();
            f.StartPosition=FormStartPosition.Manual;
            var work=Screen.PrimaryScreen.WorkingArea;
            f.Bounds=new Rectangle(work.Right-50,work.Bottom-40,work.Width+130,work.Height+70);
            f.TopMost=true;
            f.Show();f.Activate();Wait(500);
            Need(work.Contains(f.Bounds),"outside work area "+f.Bounds);
            Console.WriteLine("PASS real guest dialog fits work area");
            var list=(ListView)Find("filesList");
            if(GetForegroundWindow()!=f.Handle){
                var input=(TextBox)Find("filesFind");
                var point=input.PointToScreen(new Point(8,11));
                Cursor.Position=point;Wait(80);
                Need(WindowFromPoint(point)==input.Handle,"guest form activation");
                mouse_event(2,0,0,0,IntPtr.Zero);
                mouse_event(4,0,0,0,IntPtr.Zero);
                Wait(200);
            }
            Need(GetForegroundWindow()==f.Handle && list.CheckedItems.Count==2,"guest focus");
            Console.WriteLine("window="+f.Bounds+" dpi="+f.DeviceDpi+" work="+Screen.FromControl(f).WorkingArea);
            Application.AddMessageFilter(new PointerMessages());
            Tap(f,Find("filesClear"),2);
            Need(list.CheckedItems.Count==0 && !Find("filesApply").Enabled,"touch did not clear count="+list.CheckedItems.Count+" mouse="+Cursor.Position);
            Console.WriteLine("PASS virtual touch cleared 2 checks and blocked empty submit");
            Tap(f,Find("filesSelect"),3);
            Need(list.CheckedItems.Count==2 && Find("filesApply").Enabled,"pen did not select");
            Console.WriteLine("PASS virtual pen restored both checks");
            Need(list.Focus(),"controller target");
            ushort held=ushort.MaxValue;
            bool Dispatch(ushort key){
                object[] args={held,key};
                var cmd=edge.Invoke(null,args);
                held=(ushort)args[0];
                return cmd is ushort value && (bool)dispatch.Invoke(null,[f,value]);
            }
            Need(!Dispatch(4096) && !Dispatch(0) && !Dispatch(4098) && !Dispatch(0),"connect / chords");
            Need(Dispatch(2) && list.FocusedItem.Index==1 && !Dispatch(0),"next");
            Need(Dispatch(4096) && !Dispatch(4096) && !Dispatch(0) && list.CheckedItems.Count==1 && list.Items[0].Checked,"hold");
            Need(Dispatch(16384) && list.CheckedItems.Count==2,"X restores");
            Console.WriteLine("PASS simulated controller edge, D-pad Down, A, X, reconnect, held and simultaneous keys");
            f.Close();
            int yes=0,no=0;
            foreach(var mode in new[]{IdleAction.Lock,IdleAction.Exit}){
                using var alert=(Form)Activator.CreateInstance(asm.GetType("SessionReminderWindow",true),Instance,null,
                    [mode,(Action)(()=>yes++),(Action)(()=>no++)],null);
                alert.StartPosition=FormStartPosition.Manual;
                alert.Location=new Point(30,30);
                alert.Show();alert.Activate();Wait(450);
                var more=(Button)alert.Controls.Find("sessionContinue",true).Single();
                var now=(Button)alert.Controls.Find("sessionNow",true).Single();
                Need(work.Contains(alert.Bounds),"warning outside work area");
                if(GetForegroundWindow()!=alert.Handle){
                    var spot=alert.PointToScreen(new Point(11,9));
                    Need(WindowFromPoint(spot)==alert.Handle,"alert activation");
                    Cursor.Position=spot;Wait(60);
                    mouse_event(2,0,0,0,IntPtr.Zero);mouse_event(4,0,0,0,IntPtr.Zero);Wait(210);
                }
                more.Focus();Wait(80);
                Need((bool)dispatch.Invoke(null,[alert,(ushort)4096]),"A on Yes");
                Need((bool)dispatch.Invoke(null,[alert,(ushort)8]) && now.Focused,"right on No");
                Need((bool)dispatch.Invoke(null,[alert,(ushort)4096]),"A on No");
                Tap(alert,more,2);
                Tap(alert,now,3);
                alert.Close();
            }
            Need(yes==4 && no==4,"warning action count "+yes+"/"+no);
            Console.WriteLine("PASS both prompts, virtual touch and pen plus simulated controller on Ja and Nein");
            var originalPolicy=LocalSessionPolicy.Read();
            using(var settings=(Form)Activator.CreateInstance(asm.GetType("SessionOptionsWindow",true),Instance,null,[],null)){
                settings.StartPosition=FormStartPosition.Manual;
                settings.Location=new Point(12,12);
                settings.Size=new Size(580,435);
                settings.TopMost=true;
                settings.Show();settings.Activate();Wait(350);
                Control Field(string name)=>settings.Controls.Find(name,true).Single();
                var keyBox=(CheckBox)Field("enableBossKey");
                var rate=(NumericUpDown)Field("bossRate");
                var modeBox=(CheckBox)Field("enableBossMode");
                var confirmBox=(CheckBox)Field("bossConfirm");
                var viewport=(Panel)Field("readingViewport");
                void OnScreen(Control c){
                    Wait(80);
                    Need(c.ContainsFocus && viewport.RectangleToScreen(viewport.ClientRectangle).Contains(c.RectangleToScreen(c.ClientRectangle)),
                        "target not fully visible "+c.Name);
                }
                void Press(ushort buttons){Need((bool)dispatch.Invoke(null,[settings,buttons]),"controller "+buttons);Wait(75);}
                Need(keyBox.Focus(),"boss focus");OnScreen(keyBox);
                Need(!keyBox.Checked && !rate.Enabled && !modeBox.Checked && !confirmBox.Enabled,"initially off");
                Tap(settings,keyBox,2);
                Need(keyBox.Checked && rate.Enabled,"touch activate Boss Key");
                Press(8);OnScreen(rate);
                Press(1);
                Need(rate.Value==1.25m,"D-pad increase decimal");
                Press(2);
                Need(rate.Value==1m,"D-pad restore decimal");
                Press(8);OnScreen(Field("bossShortcut"));
                Press(4096);Need(!((CheckBox)Field("bossShortcut")).Checked,"disable keyboard shortcut");
                Press(8);OnScreen(Field("bossMinimize"));
                Press(8);OnScreen(modeBox);
                Tap(settings,modeBox,3);
                Need(modeBox.Checked && confirmBox.Enabled,"pen activate Boss Mode");
                Press(8);OnScreen(confirmBox);
                Press(4096);Need(!confirmBox.Checked,"disable confirm");
                Press(4);OnScreen(modeBox);
                Press(4096);Need(!confirmBox.Enabled,"mode off");
                Press(8);OnScreen(Field("sessionSave"));
                Press(8192);
                Need(settings.DialogResult==DialogResult.Cancel,"cancel without changing preferences");
                settings.Close();
                Need(LocalSessionPolicy.Read()==originalPolicy,"cancel changed saved policy");
                Console.WriteLine("PASS virtual touch and pen, simulated controller, decimal limit, skip disabled controls and discard");
            }
            using(var lab=(Form)Activator.CreateInstance(asm.GetType("InputCheckWindow",true),Instance,null,[],null)){
                lab.StartPosition=FormStartPosition.Manual;
                lab.Location=new Point(12,12);
                lab.TopMost=true;lab.Show();lab.Activate();Wait(410);
                var target=(Button)lab.Controls.Find("inputTry",true).Single();
                var status=(Label)lab.Controls.Find("inputResult",true).Single();
                var display=(Label)lab.Controls.Find("inputDisplay",true).Single();
                Need(target.Focused && work.Contains(lab.Bounds) && display.Text.Contains(lab.DeviceDpi+" DPI"),"input lab ready");
                void Report(string kind){
                    Wait(140);
                    Need(status.Text.StartsWith(kind+" · "),kind+" misidentified as "+status.Text);
                    Need(status.AccessibleName.Contains(status.Text),"missing name");
                    Console.WriteLine("PASS input surface "+status.Text);
                }
                Tap(lab,target,2);Report("Touch");
                Tap(lab,target,3);Report("Pin");
                Need((bool)dispatch.Invoke(null,[lab,(ushort)4096]),"controller sample");
                Report("Controller");
                Need((bool)target.GetType().GetMethod("ProcessDialogKey",Instance).Invoke(target,[Keys.Enter]),"enter");
                Report("Keyboard");
                target.PerformClick();Report("Activation without device specification");
                Cursor.Position=target.PointToScreen(new Point(target.Width/2,target.Height/2));Wait(100);
                Need(GetForegroundWindow()==lab.Handle && WindowFromPoint(Cursor.Position)==target.Handle,"mouse surface");
                mouse_event(2,0,0,0,IntPtr.Zero);Wait(50);mouse_event(4,0,0,0,IntPtr.Zero);
                Report("Mouse");
                lab.Location=new Point(20,20);Wait(100);
                Need(display.Text.Contains("Monitorwechsel 0") && display.Text.Contains("Skalierungswechsel 0"),"move within one screen");
                ((Button)lab.Controls.Find("inputReset",true).Single()).PerformClick();
                Need(status.Text.StartsWith("Not yet") && target.Focused,"lab reset");
                lab.Close();
            }
            OfflineTestGuard.Verify();
            return 0;
        }catch(Exception e){Console.WriteLine(e);return 1;}
    }
}
