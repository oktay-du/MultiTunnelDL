using System;
using System.IO;
using System.Linq;
using System.Drawing;
using System.Reflection;
using System.Windows.Forms;
using System.Collections.Generic;
using System.Security.Cryptography;
using MultiTunnelDL.Core;

internal class LocalProfileFixture
{
    [STAThread]
    static int Main(string[] args)
    {
        if(Environment.GetEnvironmentVariable("MTDL_UIA_ISOLATED")!="1" ||
           Environment.UserName!="WDAGUtilityAccount" ||
           Environment.CurrentDirectory!=@"C:\mt\dist\Windows" ||
           Environment.GetEnvironmentVariable("MULTITUNNELDL_DATA")!=@"C:\mt\UiData")return 93;
        typeof(OfflineTestGuard).GetMethod("Seal",BindingFlags.NonPublic|BindingFlags.Static).Invoke(null,null);
        try { if(args.Length==0){
            Assembly.LoadFrom("MultiTunnelDL.dll").GetType("ApplicationConfiguration",true)
                .GetMethod("Initialize",BindingFlags.Static|BindingFlags.NonPublic|BindingFlags.Public).Invoke(null,null);
            Console.WriteLine("DPI "+Application.HighDpiMode);
            Check();
        }else CheckStartup(args.Single()); typeof(OfflineTestGuard).GetMethod("Verify",BindingFlags.NonPublic|BindingFlags.Static).Invoke(null,null);return 0; }
        catch(Exception ex){Console.WriteLine(ex.GetType().Name+" "+(ex is InvalidOperationException?ex.Message:"")+" "+ex.StackTrace);return 1;}
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern IntPtr WindowFromPoint(Point point);
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern void mouse_event(uint flags,uint x,uint y,uint data,IntPtr extra);

    // Each stage runs in its own process in the offline guest. Only suppressed
    // invocations reach the real desktop entry point. Never run the engine.
    static void CheckStartup(string stage)
    {
        void Need(bool ok){if(!ok)throw new InvalidOperationException("startup "+stage);}
        Need(OfflineTestGuard.IsSealed);
        if(stage is "startup" or "retry" or "link")
        {
            string[] call=stage=="link"?["--open","example.nzb"]:["--startup"];
            Need(DesktopStartupPause.Suppress(call));
            var entry=Assembly.LoadFrom("MultiTunnelDL.dll").EntryPoint;
            entry.Invoke(null,new object[]{call});
            Need(DesktopStartupPause.Pending && Application.OpenForms.Count==0);
        }
        else
        {
            LocalUsers.InitializeStandard();
            if(stage=="pause")
            {
                if(!LocalUsers.List().Any(u=>u.Name=="Other startup fixture"))
                    LocalUsers.Create("Other startup fixture");
                DesktopStartupPause.Pause();
                Need(DesktopStartupPause.Pending);
            }
            else if(stage=="other")
            {
                var other=LocalUsers.List().Single(u=>u.Name=="Other startup fixture");
                LocalUsers.Select(other.Id);
                Need(!LocalUsers.Locked && !DesktopStartupPause.ResumeAfterOpen([]) && DesktopStartupPause.Pending);
            }
            else if(stage=="manual")
                Need(!LocalUsers.Locked && LocalUsers.Standard && !DesktopStartupPause.Suppress([]) &&
                     DesktopStartupPause.ResumeAfterOpen([]) && !DesktopStartupPause.Pending);
            else Need(stage=="allowed" && !DesktopStartupPause.Suppress(["--startup"]));
        }
        Console.WriteLine($"PASS pid={Environment.ProcessId} stage={stage} paused={DesktopStartupPause.Pending}");
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool GetKeyboardState(byte[] keys);
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool SetKeyboardState(byte[] keys);
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern IntPtr GetLastActivePopup(IntPtr owner);
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr window,out uint process);
    [System.Runtime.InteropServices.DllImport("user32.dll",CharSet=System.Runtime.InteropServices.CharSet.Unicode)]
    static extern int GetWindowText(IntPtr window,System.Text.StringBuilder title,int size);
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr window,int message,IntPtr word,IntPtr data);

    // Synthetic modifier state is scoped to this guest UI thread. No global keys.
    static bool SendBossShortcut(Control target)
    {
        var before=new byte[256];
        if(!GetKeyboardState(before))throw new InvalidOperationException("read thread keys");
        try{
            var keys=new byte[256];
            keys[0x10]=keys[0x11]=128;
            var message=Message.Create(target.Handle,0x100,(IntPtr)Keys.B,(IntPtr)1);
            if(!SetKeyboardState(keys))throw new InvalidOperationException("thread keys");
            return Application.FilterMessage(ref message);
        }finally{SetKeyboardState(before);}
    }

    static void Decline(Form owner,Action ask)
    {
        using var response=new System.Windows.Forms.Timer{Interval=80};
        bool answered=false;
        int guard=0;
        response.Tick+=(_,_)=>{
            if(++guard>55)Environment.Exit(69);
            var dialog=GetLastActivePopup(owner.Handle);
            if(dialog==IntPtr.Zero || dialog==owner.Handle)return;
            GetWindowThreadProcessId(dialog,out var process);
            if(process!=Environment.ProcessId)return;
            var title=new System.Text.StringBuilder(64);
            GetWindowText(dialog,title,title.Capacity);
            if(title.ToString()!="Boss Mode")return;
            response.Stop();
            answered=true;
            SendMessage(dialog,0x111,(IntPtr)7,IntPtr.Zero);
        };
        response.Start();ask();response.Stop();
        if(!answered)throw new InvalidOperationException("expected confirmation");
    }

    static void Check()
    {
        var asm=Assembly.LoadFrom("MultiTunnelDL.dll");
        var binding=BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public;
        Form Window(string name,params object[] args)
        {
            var w=(Form)Activator.CreateInstance(asm.GetType(name,true),binding,null,args,null);
            w.StartPosition=FormStartPosition.Manual;
            w.Location=new Point(40,22);
            w.Show();Application.DoEvents();
            w.Size=new Size(524,419);Application.DoEvents();
            return w;
        }
        void Need(bool condition,string check){if(!condition)throw new InvalidOperationException(check);}
        T Find<T>(Form window,string name)where T:Control=>(T)window.Controls.Find(name,true).Single();
        TextBox Box(Form w,string name)=>Find<TextBox>(w,name);
        void Click(Form w,string name)
        {
            var b=Find<Button>(w,name);
            Need(b.Enabled && b.Visible,name+" unavailable");
            b.PerformClick();Application.DoEvents();
        }
        void Key(Form w,Keys keys)
        {
            var e=new KeyEventArgs(keys);
            typeof(Control).GetMethod("OnKeyDown",binding).Invoke(w,new object[]{e});
            Application.DoEvents();Need(e.Handled,"unhandled "+keys);
        }
        IEnumerable<Control> Walk(Control c)
        {
            foreach(Control item in c.Controls)
            {
                if(item is ButtonBase or TextBox or ListBox or NumericUpDown or ComboBox)yield return item;
                else foreach(var child in Walk(item))yield return child;
            }
        }
        int checks=0;
        void Layout(Form w,string prefix)
        {
            float baseline=w.Font.SizeInPoints;
            for(int i=0;i<4;i++)
            {
                if(i!=0)Key(w,Keys.Control|Keys.Add);
                int percent=new[]{100,125,150,200}[i];
                Need(Math.Abs(w.Font.SizeInPoints-baseline*percent/100f)<0.1,"font size");
                var viewport=Find<Panel>(w,"readingViewport");
                var items=Walk(w).Where(c=>c.Visible && c.Enabled && c.TabStop).ToArray();
                foreach(bool back in new[]{false,true})
                {
                    items[0].Focus();Application.DoEvents();
                    var seen=new HashSet<Control>();
                    for(int j=0;j<items.Length+4;j++)
                    {
                        var selected=items.SingleOrDefault(c=>c.ContainsFocus);
                        if(selected!=null)
                        {
                            if(!seen.Add(selected))break;
                            Need(selected.Name!="" && !string.IsNullOrWhiteSpace(selected.AccessibilityObject.Name),"name "+selected.Name);
                            var visible=viewport.Contains(selected)?viewport.RectangleToScreen(viewport.ClientRectangle):w.RectangleToScreen(w.ClientRectangle);
                            var rectangle=selected.RectangleToScreen(selected.ClientRectangle);
                            if(!visible.Contains(rectangle))
                                for(Control parent=selected;parent!=null;parent=parent.Parent)
                                    Console.WriteLine(parent.GetType().Name+" "+parent.Name+" "+parent.Bounds+" display="+parent.DisplayRectangle);
                            Need(rectangle.Width>3 && rectangle.Height>3 && visible.Contains(rectangle),
                                prefix+" "+percent+"% focus "+selected.Name+" "+rectangle+" visible "+visible);
                            checks++;
                        }
                        typeof(Form).GetMethod("ProcessDialogKey",binding).Invoke(w,new object[]{Keys.Tab|(back?Keys.Shift:Keys.None)});
                        Application.DoEvents();
                    }
                    Need(items.All(seen.Contains),"tab chain "+prefix+" "+string.Join(",",items.Except(seen).Select(item=>item.Name)));
                }
                Key(w,Keys.F6);
                Key(w,Keys.Shift|Keys.F6);
            }
            Key(w,Keys.Control|Keys.D0);
            Need(w.Font.SizeInPoints==baseline,"zoom reset");
            Console.WriteLine("OK "+prefix+" 100/125/150/200% Tab both directions, F6 and reset");
        }
        const string home=@"C:\mt\UiData";
        using(var gate=new FileStream(Path.Combine(home,"engine.lock"),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None))
            LocalUsers.InitializeStandard();
        string name="Test-"+Guid.NewGuid().ToString("N");
        string password=Convert.ToHexString(RandomNumberGenerator.GetBytes(19));
        string other=Convert.ToHexString(RandomNumberGenerator.GetBytes(19));
        using(var w=Window("LocalPasswordWindow",name,false))
        {
            Layout(w,"create");
            Box(w,"passwordFirst").Text=password;
            Box(w,"passwordRepeat").Text=other;
            Click(w,"passwordConfirm");
            Need(Box(w,"passwordFirst").TextLength==0 && !Box(w,"passwordFirst").CanUndo &&
                !LocalUsers.List().Any(u=>u.Name==name),"mismatch");
            Box(w,"passwordFirst").Text=Box(w,"passwordRepeat").Text=password;
            Click(w,"passwordConfirm");
            Need(w.DialogResult==DialogResult.OK,"create");
            w.Close();
        }
        var profile=LocalUsers.List().Single(u=>u.Name==name);
        using(var w=Window("LocalUsersWindow",true))
        {
            Layout(w,"picker");
            var list=Find<ListBox>(w,"profileList");
            list.SelectedItem=profile;
            Need(Box(w,"profileId").Text==profile.Id && LocalUsers.Standard,"profile preview");
            Click(w,"profileOpen");
            Need(w.DialogResult==DialogResult.OK && LocalUsers.Standard,"select until commit");
            w.Close();
        }
        LocalUsers.Select(profile.Id);
        Need(LocalUsers.Locked,"protected start");
        void Login(string secret,bool inspect)
        {
            using var w=Window("LocalPasswordWindow",null,false);
            if(inspect)Layout(w,"login");
            Need(Box(w,"passwordFirst").UseSystemPasswordChar,"masked entry");
            Box(w,"passwordFirst").Text=secret;Click(w,"passwordConfirm");
            Need(!LocalUsers.Locked && w.DialogResult==DialogResult.OK,"login");
            w.Close();
        }
        Login(password,true);
        Need(LocalUsers.Current().Id==profile.Id && Storage.Root!=home,"profile separation");
        using(var w=Window("LocalUsersWindow",false)){Layout(w,"manage");w.Close();}
        using(var w=Window("LocalUsersWindow",false))
        {
            w.TopMost=true;
            w.Activate();Application.DoEvents();
            if(Form.ActiveForm!=w){
                var point=new Point(w.Left+w.Width/2,w.Top+16);
                Need(point.Y<w.PointToScreen(Point.Empty).Y && WindowFromPoint(point)==w.Handle,"guest caption");
                Cursor.Position=point;Application.DoEvents();
                Need(WindowFromPoint(point)==w.Handle,"guest activation target");
                mouse_event(2,0,0,0,IntPtr.Zero);
                mouse_event(4,0,0,0,IntPtr.Zero);
                for(int i=0;i<50 && Form.ActiveForm!=w;i++){System.Threading.Thread.Sleep(15);Application.DoEvents();}
            }
            Need(Form.ActiveForm==w,"guest must have active profile form before warning");
            var guard=asm.GetType("LocalSessionGuard",true);
            using var idle=(IDisposable)Activator.CreateInstance(guard,binding,null,new object[]{w,new LocalSessionPolicy(false,5)},null);
            var baseline=guard.GetField("last",binding);
            var reminder=guard.GetField("reminder",binding);
            void Warn(){
               baseline.SetValue(idle,Environment.TickCount64-273000L);
               guard.GetMethod("Tick",binding).Invoke(idle,new object[]{null,EventArgs.Empty});
               Application.DoEvents();
            }
            Warn();
            var popup=(Form)reminder.GetValue(idle);
            Need(popup!=null && popup.Visible && Form.ActiveForm==w,"focus-safe idle warning");
            long before=(long)baseline.GetValue(idle);
            var focusHint=Message.Create(w.Handle,0x100,(IntPtr)Keys.F6,IntPtr.Zero);
            Need(((IMessageFilter)idle).PreFilterMessage(ref focusHint),"F6 must reach warning");
            Application.DoEvents();
            var resume=Find<Button>(popup,"sessionContinue");
            Need(resume.Focused && popup.Visible && before==(long)baseline.GetValue(idle),"F6 changed deadline");
            Need(popup.SelectNextControl(resume,true,true,true,true) && Find<Button>(popup,"sessionNow").Focused,"Tab to No");
            Need(popup.SelectNextControl(Find<Button>(popup,"sessionNow"),false,true,true,true) && resume.Focused,"Shift+Tab to Ja");
            Console.WriteLine("PASS F6 keeps the deadline, Tab to Nein, Shift+Tab to Ja");
            Click(popup,"sessionContinue");
            Need(!popup.Visible && Environment.TickCount64-(long)baseline.GetValue(idle)<5000,"continue idle session");
            Warn();
            guard.GetMethod("ControllerInput",BindingFlags.Static|BindingFlags.NonPublic).Invoke(null,null);
            Application.DoEvents();
            Need(reminder.GetValue(idle)==null,"controller extension");
            Console.WriteLine("OK simulated idle warning, no focus theft, extend button and controller activity");
            w.Close();
        }
        // Use the already selected, generated password profile. No operating-system
        // authentication is invoked. Guard time is set directly, not by altering Windows.
        var guardType=asm.GetType("LocalSessionGuard",true);
        var guardTime=guardType.GetField("last",binding);
        var guardWarning=guardType.GetField("reminder",binding);
        var guardTick=guardType.GetMethod("Tick",binding);
        IDisposable StartRule(Form owner,IdleAction mode)=> (IDisposable)Activator.CreateInstance(
            guardType,binding,null,new object[]{owner,new LocalSessionPolicy(false,mode==IdleAction.Off?0:2){WhenIdle=mode}},null);
        void Tick(IDisposable instance,long elapsed){
            guardTime.SetValue(instance,Environment.TickCount64-elapsed);
            guardTick.Invoke(instance,new object[]{null,EventArgs.Empty});
            Application.DoEvents();
        }
        void OpenLogin(Form w,Action trigger,bool full,bool approve,Action inspect,bool minimized=false){
            Exception error=null;
            bool visited=false;
            using var drive=new System.Windows.Forms.Timer{Interval=90};
            int retries=0;
            drive.Tick+=(_,_)=>{
                var prompt=Application.OpenForms.Cast<Form>().FirstOrDefault(x=>x.GetType().Name=="SessionLoginWindow");
                if(prompt==null){if(++retries>55){drive.Stop();Environment.Exit(66);}return;}
                drive.Stop();
                try{
                    visited=true;
                    if(full)Need(!w.Visible,"full app hidden");
                    else Need(w.Visible,"settings only must keep the workspace");
                    if(minimized){
                        Need(prompt.ShowInTaskbar && prompt.WindowState==FormWindowState.Minimized,"minimized password prompt");
                        prompt.WindowState=FormWindowState.Normal;prompt.Activate();Application.DoEvents();
                    }
                    inspect();
                    var secret=Box(prompt,"sessionPassword");
                    Need(secret.UseSystemPasswordChar && secret.Focused,"initial login focus and masking");
                    secret.Text=other;
                    Click(prompt,"sessionVerify");
                    Need(prompt.Visible && secret.TextLength==0 && !secret.CanUndo && !LocalUsers.Locked,"bad password");
                    if(full)Need(!w.Visible,"bad password exposed data");
                    if(!approve){Click(prompt,"sessionCancel");return;}
                    secret.Text=password;
                    Click(prompt,"sessionVerify");
                    Need(prompt.DialogResult==DialogResult.OK,"correct profile authentication");
                }catch(Exception ex){error=ex;prompt.DialogResult=DialogResult.Cancel;}
            };
            drive.Start();
            trigger();
            drive.Stop();
            if(error!=null)throw error;
            Need(visited,"no authentication challenge");
        }
        Need(LocalSessionPolicy.Read().Action==IdleAction.Off,"new profile default");
        using(var options=Window("SessionOptionsWindow")){
            var action=Find<ComboBox>(options,"idleAction");
            var delay=Find<NumericUpDown>(options,"idleMinutes");
            Need(action.Items.Count==4 && action.SelectedIndex==0 && !delay.Enabled,"four modes and off by default");
            action.SelectedIndex=1;
            Need(delay.Enabled,"timer input");
            delay.Value=2;
            Layout(options,"idle options");
            Click(options,"sessionSave");
            options.Close();
        }
        Need(LocalSessionPolicy.Read() is {Action:IdleAction.Settings,IdleMinutes:2},"settings restore");
        new LocalSessionPolicy().Save();
        using(var w=Window("LocalUsersWindow",false)){
            w.Activate();Application.DoEvents();
            using(var off=StartRule(w,IdleAction.Off)){
                Tick(off,12*60*60*1000L);
                Need(w.Visible && guardWarning.GetValue(off)==null,"off must do nothing");
                void Change(IdleAction mode){
                    using var editor=Window("SessionOptionsWindow");
                    Find<ComboBox>(editor,"idleAction").SelectedIndex=(int)mode;
                    if(mode!=IdleAction.Off)Find<NumericUpDown>(editor,"idleMinutes").Value=1;
                    Click(editor,"sessionSave");
                    Need(LocalSessionPolicy.Read().Action==mode,"change policy and reload");
                    editor.Close();
                }
                Change(IdleAction.Exit);
                Tick(off,35000);
                var alert=(Form)guardWarning.GetValue(off);
                Need(alert?.Visible==true && Find<Button>(alert,"sessionNow").Text.Contains("beenden"),"exit applied immediately");
                Click(alert,"sessionContinue");
                Change(IdleAction.Off);
                Tick(off,155000);
                Need(w.Visible && guardWarning.GetValue(off)==null && LocalSessionPolicy.Read().IdleMinutes==0,"off applied immediately");
                Console.WriteLine("PASS save, enable and disable without restart, persist zero timer");
            }
            using(var locked=StartRule(w,IdleAction.Lock)){
                Tick(locked,87000);
                Need(guardWarning.GetValue(locked)==null,"too early");
                Tick(locked,91500);
                var popup=(Form)guardWarning.GetValue(locked);
                Need(popup?.Visible==true && Find<Label>(popup,"sessionWarning").Text.Contains("gesperrt"),"lock warning");
                Click(popup,"sessionContinue");
                Need(w.Visible && !popup.Visible && (long)guardTime.GetValue(locked)>Environment.TickCount64-5000,"extend");
                Tick(locked,93000);
                popup=(Form)guardWarning.GetValue(locked);
                Need(Find<Button>(popup,"sessionNow").Text.Contains("sperren"),"no caption");
                OpenLogin(w,()=>Click(popup,"sessionNow"),true,true,()=>{});
                Need(w.Visible && !w.IsDisposed && !LocalUsers.Locked,"resume after No");
                var keep=Box(w,"profileName");
                keep.Text="sandbox";
                keep.Focus();
                OpenLogin(w,()=>Tick(locked,121000),true,true,()=>{});
                Need(w.Visible && keep.Text=="sandbox" && keep.Focused,"resume with input and focus");
                using var modal=new Form{Text="Sandbox sub-window"};
                var edit=new TextBox{Text="still open"};
                modal.Controls.Add(edit);
                Exception failure=null;
                modal.Shown+=(_,_)=>modal.BeginInvoke(()=>{
                    try{
                        edit.Focus();
                        OpenLogin(w,()=>Tick(locked,125000),true,true,()=>{
                            Need(!modal.Visible,"modal editor exposed");
                        });
                        Need(modal.Visible && edit.Text=="still open","modal editor lost");
                    }catch(Exception e){failure=e;}
                    finally{modal.DialogResult=DialogResult.OK;}
                });
                modal.ShowDialog(w);
                if(failure!=null)throw failure;
                Console.WriteLine("PASS second window and modal input restored after unlock");
            }
            w.Close();
        }
        Console.WriteLine("PASS four choices, default off, protected storage, Ja, Nein -> lock, deadline, bad password rejected, resume");
        using(var w=Window("LocalUsersWindow",false)){
            w.Activate();Application.DoEvents();
            using var exit=StartRule(w,IdleAction.Exit);
            Tick(exit,95000);
            var popup=(Form)guardWarning.GetValue(exit);
            Need(Find<Button>(popup,"sessionNow").Text.Contains("beenden"),"exit option");
            Click(popup,"sessionNow");
            Need(!w.Visible,"No -> close");
        }
        using(var w=Window("LocalUsersWindow",false)){
            using var exit=StartRule(w,IdleAction.Exit);
            Tick(exit,122000);
            Need(!w.Visible,"expiry without input");
        }
        if(Environment.GetEnvironmentVariable("MTDL_OBSERVE_IDLE")=="1")
        {
            using var dummy=Window("LocalUsersWindow",false);
            using var exit=(IDisposable)Activator.CreateInstance(guardType,binding,null,new object[]{dummy,
                new LocalSessionPolicy(false,1){WhenIdle=IdleAction.Exit}},null);
            long started=(long)guardTime.GetValue(exit);
            long warned=0;
            while(dummy.Visible && Environment.TickCount64-started<69000)
            {
                Application.DoEvents();
                if(warned==0 && guardWarning.GetValue(exit) is Form {Visible:true} popup)
                {
                    warned=Environment.TickCount64;
                    Need(Find<Button>(popup,"sessionContinue").Visible && Find<Button>(popup,"sessionNow").Visible,"Ja/Nein missing");
                }
                System.Threading.Thread.Sleep(10);
            }
            long ended=Environment.TickCount64;
            Console.WriteLine($"OBSERVED warningMs={warned-started} remainingMs={ended-warned} endMs={ended-started}");
            Need(!dummy.Visible && warned-started is >=30000 and <34000 && ended-started is >=60000 and <65000 &&
                ended-warned is >=26500 and <34500,"one minute idle clock");
        }
        var app=new Engine(false,false,offlineFixture:true);
        try{
            using var main=Window("MainWindow",app);
            main.Size=new Size(960,550);
            main.Activate();Application.DoEvents();
            using(var settings=StartRule(main,IdleAction.Settings)){
                var nav=(Button)main.GetType().GetField("settingsNavigation",binding).GetValue(main);
                nav.PerformClick();Application.DoEvents();
                var page=(Control)main.GetType().GetField("settingsWorkspace",binding).GetValue(main);
                Need(page!=null && page.Visible,"enter cached settings");
                Tick(settings,97000);
                Need(guardWarning.GetValue(settings)==null && page.Visible,"settings must never warn");
                Tick(settings,124000);
                Need(!page.Visible && main.Visible && main.Enabled && guardWarning.GetValue(settings)==null,"hide settings only");
                foreach(var routeName in new[]{"EditSettings","ShowProtocol"})
                {
                    var method=main.GetType().GetMethod(routeName,binding);
                    OpenLogin(main,()=>method.Invoke(main,routeName=="EditSettings"?null:new object[]{"Tor"}),
                        false,false,()=>Need(!page.Visible,"secondary route exposed"));
                    Need(!page.Visible && main.Enabled,"secondary route cancel");
                }
                foreach(var label in new[]{"Accounts","Extensions"})
                {
                    var shortcut=Walk(main).OfType<Button>().Single(x=>x.Text==label && x.Visible);
                    OpenLogin(main,shortcut.PerformClick,false,false,()=>Need(!page.Visible,"shortcut exposed"));
                    Need(!page.Visible && main.Enabled,"shortcut cancel");
                }
                Console.WriteLine("PASS EditSettings, protocol dialog, accounts and extensions rejected when cancelled");
                OpenLogin(main,nav.PerformClick,false,false,()=>Need(!page.Visible,"settings exposed"));
                Need(!page.Visible && main.Enabled && main.Visible,"cancel");
                OpenLogin(main,nav.PerformClick,false,true,()=>Need(!page.Visible,"settings exposed after cancel"));
                Need(page.Visible,"successful return");
                using(var child=new Form()){
                    child.Show(main);
                    Tick(settings,121000);
                    Need(!child.Visible && !page.Visible,"child settings editor left visible");
                }
                var visit=main.GetType().GetMethod("VisitPage",binding);
                OpenLogin(main,()=>visit.Invoke(main,new object[]{-1}),false,false,()=>Need(!page.Visible,"history exposed"));
                Need(!page.Visible,"history cancel");
                OpenLogin(main,()=>visit.Invoke(main,new object[]{-1}),false,true,()=>Need(!page.Visible,"history page visible"));
                Need(page.Visible,"history unlock failed");
                Console.WriteLine("PASS subwindow dismissed, Back cancelled, Back retried with credentials");
                main.GetType().GetMethod("ShowPage",binding).Invoke(main,new object[]{false});
                using(var regular=new Form())
                using(var editor=Window("SessionOptionsWindow")){
                    regular.Show(main);
                    editor.Owner=main;
                    Tick(settings,121000);
                    Need(regular.Visible && !editor.Visible && main.Visible,"outside settings editor and ordinary window");
                    regular.Close();
                }
                Console.WriteLine("PASS separate editor dismissed, ordinary window retained");
                Console.WriteLine("PASS settings only, no warning, workspace usable, cancel and reauthenticate");
            }
            using(var manual=StartRule(main,IdleAction.Off)){
                Need(!Find<Button>(main,"bossKey").Visible && !Find<Button>(main,"bossMode").Visible,"boss defaults");
                using(var editor=Window("SessionOptionsWindow")){
                    Find<ComboBox>(editor,"idleAction").SelectedIndex=0;
                    Need(!Find<NumericUpDown>(editor,"bossRate").Enabled && !Find<CheckBox>(editor,"bossConfirm").Enabled,"disabled without opt in");
                    Find<CheckBox>(editor,"enableBossKey").Checked=true;
                    Find<CheckBox>(editor,"enableBossMode").Checked=true;
                    Need(Find<CheckBox>(editor,"bossConfirm").Checked,"ask by default");
                    Need(Find<NumericUpDown>(editor,"bossRate").Value==1m,"1 Mbit/s");
                    Layout(editor,"boss options");
                    Click(editor,"sessionSave");
                    editor.Close();
                }
                Need(LocalSessionPolicy.Read() is {BossKey:true,BossMode:true,ConfirmBossExit:true,BossShortcut:true,MinimizeBossLogin:true,Action:IdleAction.Off},"options readback");
                Decline(main,()=>Click(main,"bossMode"));
                Need(!DesktopStartupPause.Pending && main.Visible,"no must not exit or pause");
                Console.WriteLine("PASS Boss Mode confirmation declined");
                app.SetDownloadLimitKiB(0);
                using(var child=new Form()){
                    child.Show(main);main.Activate();Application.DoEvents();
                    OpenLogin(main,()=>Click(main,"bossKey"),true,true,()=>{
                        Need(!child.Visible && app.Bandwidth().EffectiveDownloadBytesPerSecond==125000 && app.DownloadLimitKiB()==0,"boss cover and throttle");
                        app.SetDownloadLimitKiB(32);
                        Need(app.Bandwidth().EffectiveDownloadBytesPerSecond==32768,"lower concurrent limit");
                    },true);
                    Need(main.Visible && child.Visible && app.Bandwidth().EffectiveDownloadBytesPerSecond==32768,"restore windows and current limit");
                    child.Close();
                }
                app.SetDownloadLimitKiB(0);
                OpenLogin(main,()=>Need(SendBossShortcut(main),"shortcut not handled"),true,true,
                    ()=>Need(app.Bandwidth().EffectiveDownloadBytesPerSecond==125000,"key limit"),true);
                using(var editor=Window("SessionOptionsWindow")){
                    Find<CheckBox>(editor,"bossConfirm").Checked=false;
                    Find<CheckBox>(editor,"bossMinimize").Checked=false;
                    Find<CheckBox>(editor,"bossShortcut").Checked=false;
                    Find<NumericUpDown>(editor,"bossRate").Value=0.25m;
                    Click(editor,"sessionSave");
                    editor.Close();
                }
                Need(!SendBossShortcut(main),"shortcut still active");
                Console.WriteLine("PASS Ctrl+Shift+B in the app, disable shortcut while button remains enabled");
                OpenLogin(main,()=>Click(main,"bossKey"),true,true,()=>Need(app.Bandwidth().EffectiveDownloadBytesPerSecond==31250,"quarter rate"));
                Need(app.Bandwidth().EffectiveDownloadBytesPerSecond==0,"remove temporary limit");
                Console.WriteLine("PASS Boss Key hidden by default, minimized and visible login, wrong then correct password, child restore, shared 1 and 0.25 Mbit/s, stronger rule retained");
                Click(main,"bossMode");
                Need(!main.Visible && DesktopStartupPause.Pending && DesktopStartupPause.Suppress(["--startup"]) &&
                    !DesktopStartupPause.ResumeAfterOpen(["--startup"]),"pause on exit");
            }
        }finally{app.DisposeAsync().AsTask().GetAwaiter().GetResult();}
        using(var w=Window("LocalSecurityKeysWindow")){Layout(w,"security");w.Close();}
        string SubmitCode(bool reset,string input)
        {
            using var w=Window("LocalRecoveryWindow",reset);
            Layout(w,reset?"reset":"issue");
            Box(w,"recoveryVerify").Text=input;
            if(reset)Box(w,"recoveryFirst").Text=Box(w,"recoveryRepeat").Text=other;
            Click(w,"recoveryConfirm");
            var code=Box(w,"recoveryOutput");
            Need(code.Visible && code.UseSystemPasswordChar && code.TextLength==71,"code masked by default");
            Need(!Find<Label>(w,"recoveryStatus").Text.Contains(code.Text) && !Box(w,"recoveryVerify").CanUndo,"code disclosure");
            var show=Find<CheckBox>(w,"recoveryReveal");
            show.Checked=true;
            Need(!code.UseSystemPasswordChar,"manual reveal");
            string result=code.Text;
            show.Checked=false;
            Need(code.UseSystemPasswordChar,"hide again");
            w.Close();
            Need(code.TextLength==0,"wipe");
            return result;
        }
        string original=SubmitCode(false,password);
        LocalUsers.EndSession();
        Need(LocalUsers.Locked,"locked again");
        Need(!DesktopStartupPause.ResumeAfterOpen([]) && DesktopStartupPause.Pending,"locked attempt must not release");
        string next=SubmitCode(true,original);
        Need(original!=next && LocalUsers.Locked,"rotation");
        using(var w=Window("LocalRecoveryWindow",true))
        {
            Box(w,"recoveryVerify").Text=original;
            Box(w,"recoveryFirst").Text=Box(w,"recoveryRepeat").Text=password;
            Click(w,"recoveryConfirm");
            Need(!Box(w,"recoveryOutput").Visible && Box(w,"recoveryVerify").TextLength==0 && LocalUsers.Locked,"old code accepted");
            w.Close();
        }
        Login(other,false);
        Need(LocalUsers.Current().Id==profile.Id,"reset changed account");
        Need(DesktopStartupPause.ResumeAfterOpen([]) && !DesktopStartupPause.Suppress(["--startup"]),"manual release after authentication");
        Console.WriteLine("PASS Boss Mode quit and pause, automatic and locked launch blocked, release after manual authenticated opening");
        LocalUsers.EndSession();
        Console.WriteLine("OK "+checks+" focus checks, selected isolated profile, issued and rotated code, reuse rejected, login with new password, no hardware request");
    }
}
