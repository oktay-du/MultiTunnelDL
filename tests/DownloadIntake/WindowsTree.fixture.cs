// Run in the disconnected Windows Sandbox only. The provider and the consumer are separate
// processes. Neither the user's desktop nor another application's controls are enumerated.
using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Diagnostics;
using System.Collections.Generic;
using System.Threading;
using System.Runtime.InteropServices;
using System.Windows.Automation;
using System.Windows.Forms;
using MultiTunnelDL.Core;
using U=System.Windows.Automation.AutomationElement;

internal static class TreeFixture
{
    static readonly BindingFlags bind=BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Instance;
    static void Guard(string method)=>typeof(OfflineTestGuard).GetMethod(method,BindingFlags.NonPublic|BindingFlags.Static)!.Invoke(null,null);
    static void Need(bool ok,string why){if(!ok)throw new Exception(why);}
    [STAThread]
    static int Main(string[] args)
    {
        try {
            Need(Environment.GetEnvironmentVariable("MTDL_UIA_ISOLATED")=="1" &&
                Environment.CurrentDirectory.Equals(@"C:\mt\dist\Windows",StringComparison.OrdinalIgnoreCase) &&
                Environment.GetEnvironmentVariable("MULTITUNNELDL_DATA")==@"C:\mt\UiData","Sandbox input");
            Console.OutputEncoding=new System.Text.UTF8Encoding(false);Guard("Seal");
            if(args.Length==0)Run();
            else {
                Exception failure=null;
                var thread=new Thread(()=>{try{Read(args);}catch(Exception e){failure=e;}});
                thread.SetApartmentState(ApartmentState.MTA);
                thread.Start();
                Need(thread.Join(35000),"UIA deadline");
                if(failure!=null)throw new Exception("consumer",failure);
            }
            Guard("Verify");
            return 0;
        }catch(Exception e){Console.WriteLine(e);return 1;}
    }

    static void Run()
    {
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
        Control.CheckForIllegalCrossThreadCalls=true;
        var asm=Assembly.LoadFrom("MultiTunnelDL.dll");
        asm.GetType("ApplicationConfiguration",true)
            .GetMethod("Initialize",BindingFlags.Static|BindingFlags.NonPublic|BindingFlags.Public).Invoke(null,null);
        Console.WriteLine("DPI "+Application.HighDpiMode);
        Need(Application.HighDpiMode==HighDpiMode.PerMonitorV2,"production monitor scaling");
        using var ticket=Storage.TryOwn();
        LocalUsers.InitializeStandard();
        string path=Path.Combine(Storage.Root,"UI Demo.wav");
        File.WriteAllBytes(path,new byte[]{1,3,5,7});
        var job=new DownloadItem("demo","https://example.invalid/demo","example.invalid"){
            Kind="http",File=path,OwnedOutput=true,Status="Finished",CompletedAt=DateTimeOffset.UtcNow,Bytes=4,Total=4};
        var conflict=new DownloadItem("wait","https://example.invalid/demo2","example.invalid"){
            Kind="http",File=Path.Combine(Storage.Root,".dna-wait.part"),Status="Conflict",PendingOutputName="report.md",Bytes=3,Total=3};
        File.WriteAllText(conflict.File,"new");
        File.WriteAllText(Path.Combine(Storage.Root,"report.md"),"old");
        var waiting=new DownloadItem("queue","https://example.invalid/wait","example.invalid"){Kind="http",Status="Waiting"};
        Storage.Save(new State{Settings=new(){Folder=Storage.Root,Parallel=1,ProbeIntervalMinutes=0,SpeedProbeIntervalMinutes=0,
            IdleServiceProbeMinutes=0,LauncherDownloadPool=false},TorrentTrackerDefaultsSeeded=true,TorrentTrackerExtraSourcesSeeded=true,
            ProbeScheduleMigrated=true,Jobs=[job,conflict,waiting],TaskEventSequence=1,
            TaskEvents=[new(1,"demo","finished","finished","http",DateTimeOffset.UtcNow)]});
        new AiPreferences(true,false).Save();
        var engine=new Engine(false,false,offlineFixture:true);
        var failures=new List<string>();
        try {
            foreach(var m in DesktopGuide.Map())
            foreach(var page in m.Targets.Select(x=>x.Page??"").Distinct()) {
                object[] parameters=m.Screen switch{
                    "ActionSearchWindow" or "NoticeWindow" or "MediaBridgeWindow" or "DeliveryWindow" or "MainWindow"=>[engine],
                    "PictureAreaWindow"=>[new VisionFrame(40,24,new byte[40*24*4])],
                    "DownloadSummaryWindow" or "DownloadDecisionWindow"=>[engine,job.Id],
                    "LocalUsersWindow"=>[page!="Management"],
                    "LocalPasswordWindow"=>[null,true],
                    "LocalRecoveryWindow"=>[true],
                    "FileReviewWindow"=>[engine,job],
                    "ExportReviewWindow"=>[new ContentExportResult("demo","sample",true,["manifest.json"],[],[],351){
                        Recovery=new RecoveryEstimate(true,true,1,5,1,128,33554432,1,"")},"all",true],
                    "ReleaseReviewWindow"=>["Test result missing."],
                    "TaskControlWindow"=>[engine,waiting.Id],
                    "SourcePickerWindow"=>[new SearchSourceOption[]{new("service:test","Test","Usenet"),new("a","Torrent","BitTorrent")},
                        new Dictionary<string,PublicNzbIndexer>{{"service:test",new("test","Test","https://example.invalid/",false)}},
                        new Func<SearchSourceOption,bool>(_=>true)],
                    "SearchSourceWindow"=>[new Func<SearchSourceUpdate[]>(()=>[new(new("sample","Test",SearchSourcePhase.Completed,3))]),
                        new Func<bool>(()=>false),new Func<SearchHit,bool>(_=>true)],
                    "DownloadIntakeWindow"=>[engine,engine.PrepareDownloads([new("https://example.invalid/alpha.pdf"),
                        new("https://example.invalid/beta.txt")],default).GetAwaiter().GetResult(),null,null,null,false],
                    "PackageOptionsWindow"=>[engine,engine.PrepareDownloads([new("https://example.invalid/demo.pdf")],default).GetAwaiter().GetResult()[0],null,new DownloadBatchOptions(),null],
                    "ArchivePasswordsWindow"=>[engine.PrepareDownloads([new("https://example.invalid/archive.zip")],default).GetAwaiter().GetResult()[0]],
                    "TorrentFilesWindow"=>[new TorrentFileList("fixture",[new(0,"First/test.txt",44),new(2,"Second/test.txt",61)]),new int[]{0,2}],
                    "DestinationConflictWindow"=>[engine,conflict.Id],
                    "ReadingWindow" or "SpeechWindow"=>["Offline-Text"],
                    "KeyboardWindow"=>["all"],
                    "MediaMatchWindow" or "MediaPlayerWindow"=>[engine,job],
                    "VisionWindow"=>[null,0],
                    "SessionLoginWindow"=>[false],
                    "SessionReminderWindow"=>[IdleAction.Lock,(Action)(()=>{}),(Action)(()=>{})],
                    _=>Array.Empty<object>()
                };
                using var f=(Form)Activator.CreateInstance(asm.GetType(m.Screen,true),bind,null,parameters,null);
                f.StartPosition=FormStartPosition.Manual;
                f.Location=new System.Drawing.Point(5,5);
                f.Show();f.Activate();Application.DoEvents();
                if(page=="Confirmation")((Button)f.Controls.Find("conflictReplace",true).Single()).PerformClick();
                if(m.Screen=="DeliveryWindow"){
                    var pages=(TabControl)f.GetType().GetField("tabs",bind).GetValue(f);
                    pages.SelectedIndex=page switch{"Netzräume"=>1,"Privat"=>2,"Files"=>3,"Destinations"=>4,_=>0};
                }
                if(page=="Boss")f.GetType().GetMethod("ApplyBossButtons",bind).Invoke(f,new object[]{new LocalSessionPolicy{BossKey=true,BossMode=true}});
                if(page=="Tunnel")f.GetType().GetMethod("ShowPage",bind).Invoke(f,new object[]{true});
                Application.DoEvents();
                var si=new ProcessStartInfo(Environment.ProcessPath){UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,StandardOutputEncoding=System.Text.Encoding.UTF8,RedirectStandardError=true};
                foreach(string s in new[]{"exec","--runtimeconfig","MultiTunnelDL.runtimeconfig.json","MultiTunnelDL.FixtureCli.dll",
                      m.Screen,Environment.ProcessId.ToString(),f.Handle.ToInt64().ToString(),page.Length==0?"default":page})si.ArgumentList.Add(s);
                using var probe=Process.Start(si);
                var stdout=probe.StandardOutput.ReadToEndAsync();var stderr=probe.StandardError.ReadToEndAsync();var timer=Stopwatch.StartNew();
                using(var context=new ApplicationContext())
                using(var watch=new System.Windows.Forms.Timer{Interval=40})
                {
                    watch.Tick+=(_,_)=>{if(probe.HasExited || timer.ElapsedMilliseconds>39000)context.ExitThread();};
                    watch.Start();
                    Application.Run(context);
                }
                if(!probe.HasExited){throw new Exception("timeout "+m.Screen);}
                Console.WriteLine(stdout.Result);Console.WriteLine(stderr.Result);if(probe.ExitCode!=0)failures.Add(m.Screen);
                if(!f.IsDisposed)f.Close();
                Application.DoEvents();
            }
            Console.WriteLine("UIA total="+DesktopGuide.Map().Sum(m=>m.Targets.Length));
            Need(failures.Count==0,"Unresolved "+string.Join(", ",failures));
        }finally{engine.DisposeAsync().AsTask().GetAwaiter().GetResult();}
    }



    [DllImport("user32.dll")]static extern uint GetWindowThreadProcessId(IntPtr h,out int pid);
    static void Read(string[] args)
    {
        var map=DesktopGuide.Map().Single(m=>m.Screen==args[0]);
        int pid=int.Parse(args[1]);
        IntPtr window=new(long.Parse(args[2]));
        GetWindowThreadProcessId(window,out int actual);
        Need(pid==actual && pid!=Environment.ProcessId,"wrong provider");
        var root=U.FromHandle(window);
        Need(root.Current.NativeWindowHandle==window.ToInt32() && (root.Current.ProcessId==0 || root.Current.ProcessId==pid),"wrong window");
        var cache=new CacheRequest();
        foreach(var property in new[]{U.AutomationIdProperty,U.NameProperty,U.ControlTypeProperty,U.IsOffscreenProperty,
                U.HelpTextProperty,U.IsKeyboardFocusableProperty,U.IsEnabledProperty})
            cache.Add(property);
        U[] all;
        using(cache.Activate())all=root.FindAll(TreeScope.Descendants,Condition.TrueCondition).Cast<U>().ToArray();
        var errors=new List<string>();
        var targets=map.Targets.Where(x=>(x.Page??"default")==args[3]).ToArray();
        foreach(var target in targets){
            var cells=all.Where(x=>x.Cached.AutomationId==target.Id).ToArray();
            if(cells.Length!=1){errors.Add(target.Id+" count="+cells.Length);continue;}
            var info=cells[0].Cached;
            string role=info.ControlType.ProgrammaticName.Replace("ControlType.","");
            Console.WriteLine(target.Id+" "+role+" "+info.Name+" visible="+!info.IsOffscreen+" help="+info.HelpText.Length);
            if(string.IsNullOrWhiteSpace(info.Name))errors.Add(target.Id+" empty Name");
            bool matches=target.Role switch{
                "password"=>role=="Edit" && cells[0].Current.IsPassword,
                "datetime"=>role is "Pane" or "ComboBox" or "Custom" or "Edit" or "Group",
                "number"=>role is "Spinner" or "Edit","choice"=>role=="ComboBox","list"=>role=="List","table"=>role is "Table" or "DataGrid","button"=>role=="Button",
                "text"=>role=="Edit","checkbox"=>role=="CheckBox","label"=>role=="Text",
                "group"=>role is "Pane" or "Group","slider"=>role=="Slider","image"=>role=="Image",
                "status"=>role is "Text" or "StatusBar",_=>false
            };
            if(target.Role=="status" && target.Id=="actionOverview" && !info.Name.Contains("Actions"))errors.Add("status content absent");
            if(!matches)errors.Add(target.Id+" "+role);
        }
        Console.WriteLine(map.Screen+" page="+args[3]+" targets="+targets.Length+" errors="+string.Join(", ",errors));
        Need(errors.Count==0,map.Screen);
        U Widget(string name)=>all.Single(x=>x.Cached.AutomationId==name);
        void Expect(Func<bool> value,string message){
            for(int k=0;k<70;k++){if(value())return;Thread.Sleep(25);}
            throw new Exception(message);
        }
        if(map.Screen is "DownloadIntakeWindow" or "TorrentFilesWindow"){
            bool intake=map.Screen=="DownloadIntakeWindow";
            string key=intake?"intake":"files";
            var search=(ValuePattern)Widget(key+"Find").GetCurrentPattern(ValuePattern.Pattern);
            search.SetValue(intake?"alpha":"First");
            var count=Widget(key+"Count");
            Expect(()=>count.Current.Name.Contains("1 is hidden."),"filtered check count");
            ((InvokePattern)Widget(key+"ClearHidden").GetCurrentPattern(InvokePattern.Pattern)).Invoke();
            Expect(()=>count.Current.Name.Contains("1 selected") && !count.Current.Name.Contains("ausgeblendet"),"hidden selection");
            ((InvokePattern)Widget(key+"Undo").GetCurrentPattern(InvokePattern.Pattern)).Invoke();
            Expect(()=>count.Current.Name.Contains("2 selected"),"undo");
            Console.WriteLine("OK UIA "+key+" search, count, clear hidden, undo");
        }
        if(map.Screen=="DestinationConflictWindow"){
            if(args[3]=="Confirmation"){
                Need(Widget("conflictConfirm").Current.Name.Contains("Override") && Widget("conflictBack").Current.HasKeyboardFocus,"safe confirmation");
                ((InvokePattern)Widget("conflictBack").GetCurrentPattern(InvokePattern.Pattern)).Invoke();
                Expect(()=>root.FindFirst(TreeScope.Descendants,new PropertyCondition(U.AutomationIdProperty,"conflictSkip"))!=null,"review return");
            }else{
                var dest=(ValuePattern)Widget("conflictPath").GetCurrentPattern(ValuePattern.Pattern);
                Need(dest.Current.IsReadOnly && dest.Current.Value.EndsWith("report.md") && Widget("conflictLater").Current.HasKeyboardFocus,"safe initial focus");
            }
            Console.WriteLine("OK UIA conflict "+args[3]+" safe choices");
        }
        if(map.Screen=="ReleaseReviewWindow"){
            Need(Widget("releaseRefuse").Current.HasKeyboardFocus,"reject default");
            var details=(ValuePattern)Widget("releaseReason").GetCurrentPattern(ValuePattern.Pattern);
            Need(details.Current.IsReadOnly && details.Current.Value.Contains("Test result missing"),"reason");
            Console.WriteLine("OK UIA rejection focused");
        }
        if(map.Screen=="FileReviewWindow"){
            var digest=(ValuePattern)Widget("reviewDigest").GetCurrentPattern(ValuePattern.Pattern);
            Need(digest.Current.IsReadOnly && digest.Current.Value.Length==0,"unexpected auto review");
            ((InvokePattern)Widget("reviewHash").GetCurrentPattern(InvokePattern.Pattern)).Invoke();
            Expect(()=>digest.Current.Value.Length==64,"local digest");
            var entry=(ValuePattern)Widget("reviewExpected").GetCurrentPattern(ValuePattern.Pattern);
            entry.SetValue(digest.Current.Value);
            Expect(()=>Widget("reviewComparison").Current.Name.Contains("Consensus"),"digest compare");
            Console.WriteLine("OK UIA local digest, manual reference");
        }
        if(map.Screen=="TaskControlWindow"){
            ((InvokePattern)Widget("transferPause").GetCurrentPattern(InvokePattern.Pattern)).Invoke();
            Expect(()=>Widget("transferState").Current.Name.Contains("Paused"),"pause");
            Need(!Widget("transferPause").Current.IsEnabled,"pause state");
            Console.WriteLine("OK UIA waiting task paused in offline engine");
        }
        if(map.Screen=="SourcePickerWindow"){
            var query=(ValuePattern)Widget("sourcesFind").GetCurrentPattern(ValuePattern.Pattern);
            query.SetValue("Usenet");
            Expect(()=>Widget("sourcesCount").Current.Name.Contains("1 is hidden."),"source search");
            ((InvokePattern)Widget("sourcesSelect").GetCurrentPattern(InvokePattern.Pattern)).Invoke();
            Expect(()=>Widget("sourcesCount").Current.Name.Contains("1 selected"),"disabled provider");
            Console.WriteLine("OK UIA source filter with disabled indexer");
        }
        if(map.Screen=="SearchSourceWindow"){
            var pause=(TogglePattern)Widget("sourcePause").GetCurrentPattern(TogglePattern.Pattern);
            if(pause.Current.ToggleState!=ToggleState.On)pause.Toggle();
            Expect(()=>Widget("sourceTotals").Current.Name.Contains("angehalten"),"paused status");
            Need(!Widget("sourceRetry").Current.IsEnabled,"completed source retry");
            Expect(()=>Widget("sourceAttempts").Current.Name.Contains("Search source test. Finished. 3 hits."),"source summary without column navigation");
            Console.WriteLine("OK UIA source updates on hold");
        }
        if(map.Screen=="PackageOptionsWindow"){
            var rate=(ValuePattern)Widget("packageRate").GetCurrentPattern(ValuePattern.Pattern);
            rate.SetValue("abc");
            Expect(()=>!Widget("packageApply").Current.IsEnabled && Widget("packageStatus").Current.Name.Contains("KiB/s"),"accessible validation");
            rate.SetValue("300");
            Expect(()=>Widget("packageApply").Current.IsEnabled,"valid correction");
            Console.WriteLine("OK UIA package validation and correction");
        }
        if(map.Screen=="ArchivePasswordsWindow"){
            Need(Widget("archivePasswordValue").Current.IsPassword,"unmasked field");
            Console.WriteLine("OK UIA concealed input");
        }
        if(map.Screen=="ActionSearchWindow"){
            var edit=Widget("actionSearch");var label=Widget("actionOverview");
            edit.SetFocus();
            Expect(()=>edit.Current.HasKeyboardFocus,"focus search");
            var change=(ValuePattern)edit.GetCurrentPattern(ValuePattern.Pattern);
            change.SetValue("qzx-nomatch-85467");
            Expect(()=>label.Current.Name.Contains("0 Actions") && !Widget("actionOpen").Current.IsEnabled && !Widget("actionSteps").Current.IsEnabled,"empty results");
            change.SetValue("Accessibility");
            Expect(()=>label.Current.Name.Contains("1 Action") && Widget("actionOpen").Current.IsEnabled && Widget("actionSteps").Current.IsEnabled,"matching results");
            Need(edit.Current.HasKeyboardFocus,"editing must retain focus");
            Console.WriteLine("OK UIA editing/empty state/live result/focus");
        }
        if(map.Screen=="AccessibilityWindow"){
            var motion=Widget("accessMotion");
            var toggle=(TogglePattern)motion.GetCurrentPattern(TogglePattern.Pattern);
            var before=toggle.Current.ToggleState;
            toggle.Toggle();Expect(()=>toggle.Current.ToggleState!=before,"motion enabled");
            toggle.Toggle();Expect(()=>toggle.Current.ToggleState==before,"motion restored");
            Need(Widget("applyAccess").TryGetCurrentPattern(InvokePattern.Pattern,out _),"apply action");
            Console.WriteLine("OK UIA toggle and restore, apply exposed");
        }
        if(map.Screen is "DownloadSummaryWindow" or "DownloadDecisionWindow"){
            string prefix=map.Screen=="DownloadSummaryWindow"?"summary":"decision";
            var find=(ValuePattern)Widget(prefix+"Find").GetCurrentPattern(ValuePattern.Pattern);
            var count=Widget(prefix+"Hits");
            find.SetValue("nonmatching search text");
            Expect(()=>count.Current.Name.Contains("No hit") && !Widget(prefix+"Next").Current.IsEnabled,"empty");
            find.SetValue(prefix=="summary"?"Protocol":"Account");
            Expect(()=>count.Current.Name.Contains("Hit 1 of") && Widget(prefix+"Next").Current.IsEnabled,"search detail");
            Console.WriteLine("OK UIA diagnostic search and empty results");
        }
        if(map.Screen=="ReadingWindow"){
            var value=(ValuePattern)Widget("readingText").GetCurrentPattern(ValuePattern.Pattern);
            Need(value.Current.IsReadOnly && value.Current.Value=="Offline-Text","read-only snapshot");
            Console.WriteLine("OK UIA snapshot content");
        }
        if(map.Screen=="SpeechWindow"){
            var text=(ValuePattern)Widget("speechText").GetCurrentPattern(ValuePattern.Pattern);
            Need(text.Current.IsReadOnly && text.Current.Value=="Offline-Text","speech source");
            Expect(()=>!Widget("speechStatus").Current.Name.Contains("Loaded …"),"voice list loading");
            Need(!Widget("speechPause").Current.IsEnabled && !Widget("speechStop").Current.IsEnabled,"unexpected automatic speech");
            Console.WriteLine("OK UIA speech text and no auto-start");
        }
        if(map.Screen=="TextLabWindow"){
            var input=(ValuePattern)Widget("notesSource").GetCurrentPattern(ValuePattern.Pattern);
            var term=(ValuePattern)Widget("notesQuery").GetCurrentPattern(ValuePattern.Pattern);
            input.SetValue("Hinweise\r\nFreier Speicherplatz 8 GB\r\nNach dem Kopieren abmelden");
            term.SetValue("How much storage space do I need?");
            var jump=Widget("notesJump");
            Need(!jump.Current.IsEnabled,"jump before query");
            ((InvokePattern)Widget("notesAsk").GetCurrentPattern(InvokePattern.Pattern)).Invoke();
            Expect(()=>jump.Current.IsEnabled && Widget("notesStatus").Current.Name.Contains("1 of 1"),"UIA response");
            var items=Widget("notesResults").FindAll(TreeScope.Children,new PropertyCondition(U.ControlTypeProperty,ControlType.ListItem));
            Need(items.Count==1 && items[0].Current.Name.Contains("8 GB"),"result description");
            // The out-of-process reader may own the desktop focus. Establish a
            // keyboard origin distinct from the desired destination before invoking.
            jump.SetFocus();
            Expect(()=>jump.Current.HasKeyboardFocus && !Widget("notesSource").Current.HasKeyboardFocus,"jump button focus before invoke");
            ((InvokePattern)jump.GetCurrentPattern(InvokePattern.Pattern)).Invoke();
            Expect(()=>Widget("notesSource").Current.HasKeyboardFocus,"jump focus");
            var text=(TextPattern)Widget("notesSource").GetCurrentPattern(TextPattern.Pattern);
            var ranges=text.GetSelection();
            Need(ranges.Length==1 && ranges[0].GetText(-1).Trim()=="Free storage space 8 GB","UIA selection");
            term.SetValue("Amended");
            Expect(()=>!jump.Current.IsEnabled,"stale target");
            Console.WriteLine("OK UIA typed question, invoked search, verified exact source selection and invalidation");
        }
        if(map.Screen=="WindowsAiWindow"){
            var list=Widget("aiFeatures");
            var options=list.FindAll(TreeScope.Children,new PropertyCondition(U.ControlTypeProperty,ControlType.ListItem));
            Need(options.Count==LocalAssistance.Features().Length,"list items");
            var choice=(SelectionItemPattern)options[1].GetCurrentPattern(SelectionItemPattern.Pattern);
            choice.Select();
            Expect(()=>choice.Current.IsSelected && Widget("aiDetail").Current.Name.Contains(LocalAssistance.Features()[1].Detail),"details follow selected item");
            Console.WriteLine("OK UIA list item selection and feature detail");
        }
    }
}
