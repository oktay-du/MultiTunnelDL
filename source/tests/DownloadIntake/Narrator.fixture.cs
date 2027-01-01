// Interactive Windows Sandbox only. Never use real profiles or a redirected clipboard.
// Start the chosen screen reader in the disconnected guest before running this fixture.
using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using MultiTunnelDL.Core;

internal static class NarratorChecks
{
    const BindingFlags Bind=BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Instance;
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern IntPtr WindowFromPoint(Point point);
    [DllImport("user32.dll")] static extern void mouse_event(uint flags,uint x,uint y,uint data,IntPtr info);
    [DllImport("user32.dll")] static extern void keybd_event(byte key,byte scan,int flags,IntPtr extra);
    static void Need(bool ok,string msg){if(!ok)throw new Exception(msg);}
    [DllImport("user32.dll",SetLastError=true)]
    static extern uint MsgWaitForMultipleObjectsEx(uint n,IntPtr handles,uint ms,uint mask,uint flags);
    static void Wait(int ms){
        // A fixed Sleep on the STA adds a full delay to every cross-process UIA/MSAA
        // call. Wake immediately for messages, just like the application's message loop.
        long until=Environment.TickCount64+ms;
        while(true){
            Application.DoEvents();
            long remaining=until-Environment.TickCount64;
            if(remaining<=0)return;
            Need(MsgWaitForMultipleObjectsEx(0,IntPtr.Zero,(uint)Math.Min(remaining,45),0x4ff,4)!=uint.MaxValue,"UI wait");
        }
    }
    static void Guard(string name)=>typeof(OfflineTestGuard).GetMethod(name,BindingFlags.Static|BindingFlags.NonPublic).Invoke(null,null);
    static Control Find(Form f,string id)=>f.Controls.Find(id,true).Single();
    static void Foreground(Form f){
        Need(!f.IsDisposed,"closed guest dialog");
        if(GetForegroundWindow()==f.Handle)return;
        Wait(320);f.Activate();Wait(240);
        if(GetForegroundWindow()!=f.Handle){
            // Only the caption of this specific test window. No commands while focus is elsewhere.
            var point=new Point(f.Left+f.Width/2,f.Top+18);
            Need(WindowFromPoint(point)==f.Handle && point.Y<f.PointToScreen(Point.Empty).Y,"caption "+f.Text);
            Cursor.Position=point;Wait(100);
            Need(WindowFromPoint(point)==f.Handle,"covered guest caption");
            mouse_event(2,0,0,0,IntPtr.Zero);
            mouse_event(4,0,0,0,IntPtr.Zero);Wait(420);
        }
        Need(GetForegroundWindow()==f.Handle,"lost guest dialog "+f.Text);
        Console.WriteLine("recovered foreground "+f.GetType().Name);
    }
    static void Bring(Form f,Control safe){
        f.TopMost=true;
        f.Location=new Point(4,4);
        f.Activate();Wait(160);
        if(GetForegroundWindow()!=f.Handle){
            Need(safe is TextBox && safe.Visible && safe.Enabled && safe.FindForm()==f,"safe target");
            var pt=safe.PointToScreen(new Point(9,10));
            Cursor.Position=pt;Wait(80);
            Need(WindowFromPoint(pt)==safe.Handle,"covered test entry");
            mouse_event(2,0,0,0,IntPtr.Zero);
            mouse_event(4,0,0,0,IntPtr.Zero);
            Wait(260);
        }
        Foreground(f);
    }
    static void Key(byte k,bool release){
        keybd_event(k,(byte)(k==45?82:0),(k==45?1:0)|(release?2:0),IntPtr.Zero);
    }
    static void Chord(Form f,params byte[] keys){
        Foreground(f);
        int down=0;
        try {foreach(byte key in keys){Key(key,false);down++;Wait(35);}}
        finally{while(down>0){Key(keys[--down],true);Wait(25);}}
    }
    static string ClipboardAccess(bool clear){
        // The guest reader can still own the clipboard for the last few milliseconds of its update.
        for(int pass=0;;pass++){
            try{
                if(!clear)return Clipboard.GetText();
                Clipboard.Clear();return "";
            }catch(ExternalException ex)when(ex.HResult==unchecked((int)0x800401D0) && pass<20){Wait(45);}
        }
    }
    // Check the actual NVDA speech requests in the disposable profile. Output
    // only counts and test IDs. Even when a test fails, never export raw speech.
    static readonly string second=Environment.GetEnvironmentVariable("MTDL_SECOND_READER");
    static StreamReader speech;
    static Process observer;
    static readonly System.Collections.Concurrent.ConcurrentQueue<string> phrases=new();
    static int lines, successfulAudio;
    static long audioBytes;
    static void PrepareReader(){
        int session=Process.GetCurrentProcess().SessionId;
        var expected=second switch {"jaws"=>"jfw", "nvda"=>"nvda", "offline-voice"=>"", null=>"Narrator", _=>throw new InvalidOperationException("reader")};
        foreach(string name in new[]{"jfw","nvda","Narrator"}){
            int active=Process.GetProcessesByName(name).Count(p=>p.SessionId==session);
            Need(active==(expected==name?1:0),"one guest reader at a time: "+name);
        }
        if(second=="jaws"){
            Need(Environment.GetEnvironmentVariable("MTDL_GUEST_JAWS")=="local-clipboard","isolated JAWS clipboard");
            var reader=Process.GetProcessesByName("jfw").Single(x=>x.SessionId==session);
            Need(reader.MainModule.FileName.Equals(@"C:\Program Files\Freedom Scientific\JAWS\2027\jfw.exe",StringComparison.OrdinalIgnoreCase),"guest JAWS path");
            Console.WriteLine("JAWS "+reader.MainModule.FileVersionInfo.ProductVersion+" isolated guest history");
            jawsPid=reader.Id;
        }else if(second=="nvda"){
            var p=Process.GetProcessesByName("nvda").Single(x=>x.SessionId==Process.GetCurrentProcess().SessionId);
            Need(string.Equals(p.MainModule.FileName,Path.GetFullPath("NVDA\\nvda.exe"),StringComparison.OrdinalIgnoreCase),"guest NVDA");
            string path=@"C:\mt\nvda.log";
            var source=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
            source.Seek(0,SeekOrigin.End);
            speech=new StreamReader(source,new System.Text.UTF8Encoding(false));
            Console.WriteLine("NVDA "+p.MainModule.FileVersionInfo.ProductVersion+" speech requests");
        }else if(second==null){
            Need(Environment.GetEnvironmentVariable("MTDL_GUEST_NARRATOR")=="local-clipboard","isolated Narrator");
        }
    }
    static void StartObserver(Form f){
        if(second!="offline-voice")return;
        Need(observer==null,"previous reader");
        var process=new Process{StartInfo=new ProcessStartInfo(Path.GetFullPath("GuestReader.fixture.exe")){
            UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,
            StandardOutputEncoding=System.Text.Encoding.UTF8,ArgumentList={Environment.ProcessId.ToString(),f.Handle.ToInt64().ToString()}
        }};
        bool ready=false;
        process.OutputDataReceived+=(_,e)=>{
            if(e.Data=="READY")Volatile.Write(ref ready,true);
            else if(e.Data!=null)phrases.Enqueue(e.Data);
        };
        Need(process.Start(),"start speech process");
        observer=process;process.BeginOutputReadLine();
        long stop=Environment.TickCount64+12000;
        while(!Volatile.Read(ref ready) && !process.HasExited && Environment.TickCount64<stop)Wait(40);
        Need(ready,"listener init, status="+(process.HasExited?process.ExitCode:-1));
    }
    static void CloseObserver(){
        if(observer==null)return;
        var proc=observer;
        observer=null;
        using(proc){
            long stop=Environment.TickCount64+8000;
            while(!proc.HasExited && Environment.TickCount64<stop)Wait(40);
            Need(proc.HasExited && proc.ExitCode==0,"speech rendering, status="+(proc.HasExited?proc.ExitCode:-1));
            proc.WaitForExit();
            while(phrases.TryDequeue(out _)){}
        }
    }
    static string Normalize(string s)=>System.Text.RegularExpressions.Regex.Replace(s.ToLowerInvariant(),@"[^\p{L}\p{N}]+"," ").Trim();
    static void FromSpeech(Form f,string step,string[] expected){
        Foreground(f);
        Console.WriteLine("Begin "+step+" "+DateTime.Now.ToString("HH:mm:ss.fff"));
        long start=Environment.TickCount64;
        bool found=false;
        int count=0;
        string token="";
        void Inspect(string s){
            Need(!s.Contains("TestSecret",StringComparison.OrdinalIgnoreCase),"masked data spoken");
            count++;lines++;
            var words=Normalize(s);
            // The role is announced separately, or with reader-specific punctuation.
            bool match=expected.Where(t=>t!="*****").Any(t=>{
                var term=Normalize(t.Replace(", button",""));
                return term.Length>0 && (" "+words+" ").Contains(" "+term+" ",StringComparison.Ordinal);
            });
            if(match){found=true;token=step;}
        }
        do{
            Wait(85);
            if(second=="nvda"){
                while(speech.ReadLine() is {} value){
                    if(value.StartsWith("Speaking [",StringComparison.Ordinal))Inspect(value);
                }
            }else{
                while(phrases.TryDequeue(out string value)){
                    var fields=value.Split(' ',3);
                    Need(fields.Length==3 && fields[0]=="SAID" && long.Parse(fields[1])>256,"guest rendered audio");
                    audioBytes+=long.Parse(fields[1]);successfulAudio++;Inspect(fields[2]);
                }
                Need(observer!=null && !observer.HasExited,"closed voice process");
            }
            if(found && Environment.TickCount64-start>=1200)break;
        }while(Environment.TickCount64-start<3800);
        Foreground(f);
        if(found){checkedPhrases++;Console.WriteLine("PASS "+token+" sentences="+count);}
        else {failures.Add(step);Console.WriteLine("Missing "+step+" sentences="+count);}
    }
    // JAWS has a built-in command to copy the last 500 announcements. Use
    // only the new suffix since the preceding control. If there is no shared
    // boundary, do not attribute older speech to the current action.
    static int jawsPid;
    static string[] previousSpeech=Array.Empty<string>();
    static int NewSpeechStart(string[] earlier,string[] next)
    {
        for(int n=Math.Min(earlier.Length,next.Length);n>0;n--)
            if(earlier.AsSpan(earlier.Length-n).SequenceEqual(next.AsSpan(0,n)))return n;
        return earlier.Length==0 ? 0 : -1;
    }

    static string[] GuestHistory(Form f)
    {
        Foreground(f);
        using var reader=Process.GetProcessById(jawsPid);
        Need(!reader.HasExited && reader.SessionId==Process.GetCurrentProcess().SessionId,"JAWS stopped");
        ClipboardAccess(true);
        try{
            // Injected key chords can reach the application instead of the
            // reader. Invoke only JAWS's own history command, never SayString.
            var type=Type.GetTypeFromProgID("FreedomSci.JawsApi",throwOnError:true);
            var api=Activator.CreateInstance(type);
            try{
                Need(type.InvokeMember("RunScript",BindingFlags.InvokeMethod,null,api,
                    new object[]{"CopySpeechHistoryToClipboard"}) is true,"JAWS history command rejected");
            }finally{Marshal.FinalReleaseComObject(api);}
            string content="";
            for(int i=0;i<35 && content.Length==0;i++){Wait(65);content=ClipboardAccess(false);}
            Need(GetForegroundWindow()==f.Handle,"focus lost during JAWS command");
            Need(content.Length is >0 and <=1048576,"JAWS history not returned");
            Need(!content.Contains("TestSecret",StringComparison.OrdinalIgnoreCase),"masked data spoken");
            return content.Split(new[]{'\r','\n'},StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries);
        }finally{ClipboardAccess(true);}
    }
    static void CheckJaws(Form f,string step,string[] options)
    {
        Wait(1800);
        string[] current=GuestHistory(f);
        int start=NewSpeechStart(previousSpeech,current);
        previousSpeech=current;
        Need(start>=0,"JAWS history discontinuity "+step);
        int count=current.Length-start;
        lines+=count;
        string spoken=" "+Normalize(string.Join(" ",current.Skip(start)))+" ";
        bool match=options.Where(x=>x!="*****").Any(x=>{
            string term=Normalize(x.Replace(", button",""));
            return term.Length>0 && spoken.Contains(" "+term+" ",StringComparison.Ordinal);
        });
        if(match)checkedPhrases++;else failures.Add(step);
        Console.WriteLine((match?"PASS ":"Missing ")+step+" new="+count);
    }
    static int checkedPhrases;
    static readonly System.Collections.Generic.List<string> failures=[];
    static void Last(Form f,string step,params string[] options){
        if(second=="jaws"){CheckJaws(f,step,options);return;}
        if(second is "offline-voice" or "nvda"){FromSpeech(f,step,options);return;}
        long end=Environment.TickCount64+23500;
        bool revisited=false;
        // Do not keep interrupting queued speech with control keys. A focus
        // report (Narrator+Tab) is safe for the focused controls, never for a transient alert.
        bool repeat=step is "hidden-button" or "torrent-first" or "torrent-second" or "full-path"
             or "select-replace" or "select-skip" or "conflict-default" or "confirm-back" or "conflict-return" or "skip-confirm" or "skip-return"
             or "sources-table" or "source-return" or "source-summary" or "chat-input" or "intake-find" or "password";
        if(step is "hidden-button" or "select-replace" or "select-skip" or "confirm-back" or "skip-confirm"){
            Wait(2900);
        }
        Wait(2250);
        string before="";
        do {
            Foreground(f);
            ClipboardAccess(true);
            Chord(f,45,17,88);
            string s="";
            for(int i=0;i<15 && s.Length==0;i++){Wait(40);s=ClipboardAccess(false);}
            ClipboardAccess(true);
            Foreground(f);
            Need(!s.Contains("TestSecret",StringComparison.OrdinalIgnoreCase),"masked data spoken");
            s=s.Replace("\r"," ").Replace("\n"," ").Trim();
            if(before!=s && s.Length>0){
                Console.WriteLine(DateTime.Now.ToString("HH:mm:ss")+" "+step+" = "+s.Substring(0,Math.Min(s.Length,180)));
                before=s;
            }
            if(options.Any(o=>s.Contains(o,StringComparison.OrdinalIgnoreCase))){Console.WriteLine("PASS "+step);checkedPhrases++;return;}
            if(repeat && Environment.TickCount64>end-12800){
                Foreground(f);
                // A second focus visit is an explicit part of this test. Log it
                // separately from reports that arrived on first focus.
                Control active=f.ActiveControl;
                if(active is Button && active.CanFocus && step is not ("hidden-button" or "select-replace" or "select-skip" or "confirm-back" or "skip-confirm")){
                    var alternate=f.Controls.Find(f.GetType().Name=="DestinationConflictWindow" ? "conflictPath":"intakeFind",true).FirstOrDefault();
                    if(alternate?.CanFocus==true && alternate.Focus()){
                        Wait(680);Need(active.Focus(),"focus revisit "+step);
                        Wait(430);revisited=true;
                    }
                }
                Console.WriteLine("repeat "+step+" focusRevisited="+revisited);
                Chord(f,45,9);
                repeat=false;
            }
            Wait(2150);
        }while(Environment.TickCount64<end);
        failures.Add(step);
        Console.WriteLine("Missing "+step);
    }
    [STAThread]
    static int Main(){
        try {
            Console.OutputEncoding=new System.Text.UTF8Encoding(false);
            Need(Environment.UserName=="WDAGUtilityAccount" &&
                Environment.GetEnvironmentVariable("MTDL_UIA_ISOLATED")=="1" &&
                Environment.CurrentDirectory.Equals(@"C:\mt\dist\Windows",StringComparison.OrdinalIgnoreCase) &&
                Environment.GetEnvironmentVariable("MULTITUNNELDL_DATA")==@"C:\mt\UiData","isolated guest");
            Assembly.LoadFrom("MultiTunnelDL.dll").GetType("ApplicationConfiguration",true)
                .GetMethod("Initialize",BindingFlags.Static|BindingFlags.NonPublic|BindingFlags.Public).Invoke(null,null);
            Console.WriteLine("DPI "+Application.HighDpiMode);
            PrepareReader();
            Guard("Seal");
            Exercise();
            CloseObserver();
            speech?.Dispose();
            Console.WriteLine($"reader requests={lines} rendered={successfulAudio} pcmBytes={audioBytes}");
            Guard("Verify");
            Need(failures.Count==0,string.Join(",",failures));
            Need(checkedPhrases==(Environment.GetEnvironmentVariable("MTDL_READER_SCOPE")=="source"?5:36),"incomplete phrase coverage");
            Console.WriteLine("OK "+(second??"Narrator")+" offline, "+checkedPhrases+" phrase assertions");
            return 0;
        }catch(Exception e){Console.WriteLine(e);return 1;}
    }
    static void Exercise(){
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
        Control.CheckForIllegalCrossThreadCalls=true;
        using var ticket=Storage.TryOwn();
        LocalUsers.InitializeStandard();
        var asm=Assembly.LoadFrom("MultiTunnelDL.dll");
        using var background=new Form{Text="MultiTunnelDL", ShowInTaskbar=false,StartPosition=FormStartPosition.Manual,Bounds=new(5,5,154,68)};
        // Start on an accessible control as in the main window. An empty, unfocused
        // owner has no initial object for the reader when the first dialog opens.
        if(second!=null){
            var origin=new TextBox{AccessibleName="Sandbox test. Start of the dialogue check.",ReadOnly=true,Dock=DockStyle.Fill};
            background.Controls.Add(origin);
            background.Show();Bring(background,origin);origin.Focus();
            background.TopMost=false;
            Wait(1200);
            if(second=="jaws"){
                previousSpeech=GuestHistory(background);
                Need(previousSpeech.Length>0,"empty guest history");
                Console.WriteLine("PASS JAWS history baseline");
            }
        }else {background.Show();Wait(260);}
        Form Window(string name,params object[] args){
            CloseObserver();
            var f=(Form)Activator.CreateInstance(asm.GetType(name,true),Bind,null,args,null);
            f.StartPosition=FormStartPosition.Manual;
            f.Location=new Point(4,4);
            f.Show(background);StartObserver(f);Wait(420);
            return f;
        }
        var conflict=new DownloadItem("wait","https://example.invalid/new","example.invalid"){
            Kind="http",File=Path.Combine(Storage.Root,".dna-wait.part"),Status="Conflict",PendingOutputName="report.md",Bytes=3,Total=3};
        File.WriteAllText(conflict.File,"new");
        string original=Path.Combine(Storage.Root,"report.md");
        File.WriteAllText(original,"old");
        Storage.Save(new State{Settings=new(){Folder=Storage.Root,Parallel=1,ProbeIntervalMinutes=0,SpeedProbeIntervalMinutes=0,
            IdleServiceProbeMinutes=0,LauncherDownloadPool=false},TorrentTrackerDefaultsSeeded=true,TorrentTrackerExtraSourcesSeeded=true,
            ProbeScheduleMigrated=true,Jobs=[conflict]});
        new AiPreferences(true,true).Save();
        var engine=new Engine(false,false,offlineFixture:true);
        try {
            bool sourcesOnly=Environment.GetEnvironmentVariable("MTDL_READER_SCOPE")=="source";
            if(!sourcesOnly){
            var drafts=engine.PrepareDownloads([new("https://example.invalid/alpha.pdf"),
               new("https://example.invalid/beta.txt")],default).GetAwaiter().GetResult();
            using(var f=Window("DownloadIntakeWindow",engine,drafts,null,null,null,false)){
                var search=(TextBox)Find(f,"intakeFind");
                Bring(f,search);search.Focus();
                Need(search.Focused,"intake filter focus");
                Last(f,"intake-find","Filtering file name or address");
                search.Text="alpha";
                Last(f,"filtered","1 is hidden.");
                var clear=(Button)Find(f,"intakeClearHidden");
                clear.Focus();
                Last(f,"hidden-button","The hidden ones are dismissed");
                clear.PerformClick();
                Need(Find(f,"intakeUndo").Focused,"undo button focus");
                Last(f,"cleared","1 selected");
                ((Button)Find(f,"intakeUndo")).PerformClick();
                Last(f,"undo","1 is hidden.");
                f.Close();
            }
            using(var f=Window("TorrentFilesWindow",new TorrentFileList("fixture",[new(0,"Erster/Plan.txt",115),new(2,"Zweiter/Plan.txt",450)]),new[]{0,2})){
                Bring(f,Find(f,"filesFind"));
                var list=(ListView)Find(f,"filesList");
                list.Focus();
                Last(f,"torrent-first","First");
                list.Items[0].Selected=false;
                list.Items[1].Selected=list.Items[1].Focused=true;
                Last(f,"torrent-second","Second");
                Find(f,"filesPath").Focus();
                var path=(TextBox)Find(f,"filesPath");
                Need(path.AccessibleName.Contains("450 Byte") && path.Text=="Zweiter/Plan.txt","selected path and size");
                path.Select(0,0);
                Last(f,"full-path","450 Byte","Complete path");
                f.Close();
            }
            using(var f=Window("DestinationConflictWindow",engine,conflict.Id)){
                Need(Find(f,"conflictLater").Focused,"safe initial choice");
                Bring(f,Find(f,"conflictPath"));
                Find(f,"conflictLater").Focus();
                Last(f,"conflict-default","Later, button");
                var replace=(Button)Find(f,"conflictReplace");
                replace.Focus();
                Last(f,"select-replace","override ...,","Overwrite button");
                replace.PerformClick();
                Need(Find(f,"conflictBack").Focused,"back focused before overwrite");
                Last(f,"confirm-back","Overwriting not yet confirmed","Confirm override");
                ((Button)Find(f,"conflictBack")).PerformClick();
                Need(replace.Focused && File.ReadAllText(original)=="old" && File.ReadAllText(conflict.File)=="new","back");
                Last(f,"conflict-return","Overwriting canceled","override ...,");
                var skip=(Button)Find(f,"conflictSkip");
                skip.Focus();Last(f,"select-skip","skip ...,","Skip, button");skip.PerformClick();
                Need(Find(f,"conflictBack").Focused,"back focused before skip");
                Last(f,"skip-confirm","Not yet confirmed","Skip confirmation");
                ((Button)Find(f,"conflictBack")).PerformClick();
                Need(skip.Focused && File.ReadAllText(original)=="old" && File.ReadAllText(conflict.File)=="new","no skip");
                Last(f,"skip-return","Skipping canceled","skip ...,");
                f.Close();
            }
            }
            using(var f=Window("SearchSourceWindow",new Func<SearchSourceUpdate[]>(()=>[new(new("sample","Example",SearchSourcePhase.Completed,3))]),
                   new Func<bool>(()=>false),new Func<SearchHit,bool>(_=>true))){
                Bring(f,Find(f,"sourceAttempts"));
                var frozen=(CheckBox)Find(f,"sourcePause");
                frozen.Checked=false;
                Find(f,"sourceStates").Focus();
                Last(f,"sources-table","Duration and status per search source");
                Chord(f,117);Wait(500);
                Need(Find(f,"sourceAttempts").ContainsFocus,"F6 to selected source");
                Last(f,"source-summary","Search source Example. Finished. 3 hits");
                Wait(500);frozen.Checked=true;
                Last(f,"search-frozen","Only the advertisement is stopped");
                ((Button)Find(f,"sourceRefresh")).PerformClick();
                Need(Find(f,"sourceAttempts").Focused && frozen.Checked,"summary refresh changed focus");
                Chord(f,16,117);Wait(380);
                Need(Find(f,"sourceStates").Focused,"back to table via Shift F6");
                Last(f,"source-return","Duration and status per search source");
                ((Button)Find(f,"sourceRefresh")).PerformClick();
                Need(Find(f,"sourceStates").Focused && frozen.Checked,"source refresh changed focus");
                frozen.Checked=false;
                Last(f,"search-resumed","Automatic display active");
                Need(Find(f,"sourceStates").Focused && !frozen.Checked,"resuming changed focus");
                f.Close();
            }
            if(sourcesOnly)return;
            using(var f=Window("DeliveryWindow",engine)){
                var input=Find(f,"chatInput");
                Bring(f,input);
                var frozen=(CheckBox)Find(f,"chatFreeze");
                frozen.Checked=false;input.Focus();
                Last(f,"chat-input","Note in the local profile");
                Wait(500);frozen.Checked=true;
                Last(f,"chat-frozen","F5 reads the current course");
                ((Button)Find(f,"chatRefresh")).PerformClick();
                Need(input.Focused && frozen.Checked && !engine.DeliveryRunning(),"chat refresh changed focus or delivery");
                f.Close();
            }
            using(var f=Window("LocalPasswordWindow",null,true)){
                var secret=(TextBox)Find(f,"passwordFirst");
                Need(secret.UseSystemPasswordChar,"password");
                Bring(f,secret);
                Find(f,"passwordConfirm").Focus();Wait(200);
                secret.Text="TestSecret";
                secret.Focus();
                Last(f,"password","New password","*****");
                var t=asm.GetType("LocalSessionGuard",true);
                using var guard=(IDisposable)Activator.CreateInstance(t,Bind,null,[f,new LocalSessionPolicy(false,5)],null);
                t.GetField("last",Bind).SetValue(guard,Environment.TickCount64-273000L);
                t.GetMethod("Tick",Bind).Invoke(guard,[null,EventArgs.Empty]);
                Wait(300);
                Need(secret.Focused,"idle warning must preserve focus");
                Need(Application.OpenForms.Cast<Form>().Any(x=>x.Controls.Find("sessionWarning",true)
                    .Any(m=>m.Visible && m.Text.StartsWith("Sandbox-Test."))),"simulated warning marked");
                Last(f,"idle","Downloads are interrupted");
                guard.Dispose();
                using var masking=(IDisposable)Activator.CreateInstance(t,Bind,null,[f,new LocalSessionPolicy(false,5){WhenIdle=IdleAction.Lock}],null);
                t.GetField("last",Bind).SetValue(masking,Environment.TickCount64-273000L);
                t.GetMethod("Tick",Bind).Invoke(masking,[null,EventArgs.Empty]);
                Wait(300);
                Need(secret.Focused,"lock warning must preserve focus");
                Last(f,"idle-lock","Downloads continue");
                masking.Dispose();
                f.Close();
            }
            using(var f=Window("SessionOptionsWindow")){
                var mode=(ComboBox)Find(f,"idleAction");
                Foreground(f);mode.Focus();
                Last(f,"idle-mode","Action in case of inactivity");
                Need(mode.Items.Count==4,"four modes");
                mode.SelectedIndex=1;
                Last(f,"idle-settings","Only lock settings","Without warning");
                void BossOption(string target,string phrase){
                    var item=Find(f,target);
                    item.Focus();Wait(45);
                    Need(item.ContainsFocus,"boss focus "+target);
                    Last(f,target,phrase);
                }
                BossOption("enableBossKey","View Boss Key in the header");
                ((CheckBox)Find(f,"enableBossKey")).Checked=true;
                BossOption("bossRate","Common download limit");
                BossOption("bossShortcut","Use in MultiTunnelDL");
                BossOption("bossMinimize","Minimize login to the taskbar");
                BossOption("enableBossMode","View Boss Mode in the header");
                ((CheckBox)Find(f,"enableBossMode")).Checked=true;
                BossOption("bossConfirm","Ask them before they leave.");
                f.Close();
            }
            using(var f=Window("InputCheckWindow")){
                var surface=(Button)Find(f,"inputTry");
                Foreground(f);surface.Focus();
                Need(surface.Focused,"input surface");
                Last(f,"input-surface","Try the input");
                surface.PerformClick();
                Last(f,"input-result","Activation without device specification");
                f.Close();
            }
            using(var f=Window("SessionLoginWindow",false)){
                Foreground(f);Find(f,"sessionVerify").Focus();
                Last(f,"idle-login","Windows Hello Confirm");
                ((Button)Find(f,"sessionCancel")).PerformClick();
                Need(f.DialogResult!=DialogResult.OK,"unverified login");
                f.Close();
            }
        }finally{engine.DisposeAsync().AsTask().GetAwaiter().GetResult();}
    }
}
