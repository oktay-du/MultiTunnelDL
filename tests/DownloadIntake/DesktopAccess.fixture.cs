using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text;

using System.Reflection;
using System.Windows.Forms;
using MultiTunnelDL.Core;
internal class PanelFixture {
[STAThread]
static int Main(){
 if(Environment.GetEnvironmentVariable("MTDL_NATIVE_TEST_DPI")=="1"){
     Assembly.LoadFrom("MultiTunnelDL.dll").GetType("ApplicationConfiguration",true)
         .GetMethod("Initialize",BindingFlags.Static|BindingFlags.NonPublic|BindingFlags.Public).Invoke(null,null);
     if(Application.HighDpiMode!=HighDpiMode.PerMonitorV2)throw new Exception("Desktop DPI mode unavailable");
 }
 Control.CheckForIllegalCrossThreadCalls=true;int result=2;using(var run=new System.Windows.Forms.Timer{Interval=100}){run.Tick+=(s,e)=>{run.Stop();try{ result=Check(); }finally{Application.ExitThread();}};run.Start();Application.Run();}return result;}
static int Check(){
 try {
 if(Environment.GetEnvironmentVariable("MTDL_UIA_ISOLATED")!="1" ||
    !Environment.CurrentDirectory.Equals(@"C:\mt\dist\Windows",StringComparison.OrdinalIgnoreCase) ||
    Environment.GetEnvironmentVariable("MULTITUNNELDL_DATA")!=@"C:\mt\UiData")
    throw new InvalidOperationException("This fixture requires the isolated synthetic desktop profile.");
 Console.WriteLine("DPI "+Application.HighDpiMode);
 Console.WriteLine("Runtime "+Environment.Version+" "+typeof(object).Assembly.Location);
 typeof(OfflineTestGuard).GetMethod("Seal",BindingFlags.NonPublic|BindingFlags.Static).Invoke(null,null);
 var binding=BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public;

  var asm=Assembly.LoadFrom("MultiTunnelDL.dll");
 Form Window(string name,params object[] args)=>(Form)Activator.CreateInstance(asm.GetType(name,true),binding,null,args,null);
 T Field<T>(Form f,string name)=>(T)f.GetType().GetField(name,binding).GetValue(f);
 void Need(bool b,string id){if(!b)throw new Exception(id);}
 string mode=Environment.GetEnvironmentVariable("WHICH");
 if(Environment.UserName!="WDAGUtilityAccount")throw new InvalidOperationException("Only use the guest account.");
 void CheckLocalModels(){
    Need(WindowsSilica.Describe(51).Contains("Windows permission") && WindowsSilica.Describe(10).Contains("not established"),"Silica state mapping");
    Need(!new WindowsSilica().IsReady(),"offline Windows AI activation");
    try{WindowsSilica.StatusAsync(default).GetAwaiter().GetResult();throw new Exception("status spawned");}
    catch(Exception e) when(e is FormatException or NotSupportedException){}
    Console.WriteLine("PASS sealed offline guard blocked Windows model activation");
    string install=@"C:\mt\UiData\ModelFixture";
    string folder=Path.Combine(install,"Models","Phi3");
    Directory.CreateDirectory(folder);
    var method=asm.GetType("LocalModelPackage",true).GetMethod("HasDecoder",BindingFlags.Static|BindingFlags.NonPublic);
    string configPath=Path.Combine(folder,"genai_config.json");
    string decoderPath=Path.Combine(folder,"decoder.onnx");
    string tokens=Path.Combine(folder,"tokenizer.json");
    const string valid="""{"model":{"type":"phi3","context_length":4096,"decoder":{"filename":"decoder.onnx","session_options":{"provider_options":[]}}}}""";
    int scenarios=0;
    void Verify(string config,bool expected=false){
       File.WriteAllText(configPath,config);
       Need((bool)method.Invoke(null,new object[]{install})==expected,"package check "+(++scenarios));
    }
    try{
       File.WriteAllText(decoderPath,"");
       File.WriteAllText(tokens,"{}");
       Verify(valid);
       File.WriteAllBytes(decoderPath,new byte[]{1,2,3}); // Layout only. Never load these bytes.
       Verify(valid,true);
       Verify(valid.Replace("4096","3328"));
       Verify(valid.Replace("phi3","other"));
       Verify(valid.Replace("[]","[{}]"));
       Verify(valid.Replace("provider_options","custom_ops_library"));
       Verify(valid.Replace("decoder.onnx","../outside.onnx"));
       Verify(valid.Replace("decoder.onnx","https://example.invalid/decoder.onnx"));
       Verify(valid.Replace("decoder.onnx","missing.onnx"));
       Verify(valid.Replace("4096","4096,\"context_length\":4096"));
       Verify("{");
       Verify(valid+new string(' ',262145));
       File.WriteAllText(tokens,"");
       Verify(valid);
       Console.WriteLine("PASS "+scenarios+" isolated model layout cases, no model executed");
    }finally{
       File.Delete(tokens);File.Delete(decoderPath);File.Delete(configPath);
    }
 }
 CheckLocalModels();

 using var ticket=Storage.TryOwn();
 LocalUsers.InitializeStandard();
 // Exercise the production refusal path without ever showing a real Windows prompt.
 if(!OfflineTestGuard.IsSealed || LocalUsers.PasswordProfile)throw new Exception("expected isolated standard session");
 var priorPolicy=LocalSessionPolicy.Read();
 Need(priorPolicy.Action==IdleAction.Off && !priorPolicy.EndOnLock,"standard policy");
 using(var pref=Window("SessionOptionsWindow")){
     pref.Show();Application.DoEvents();
     var modeBox=Field<ComboBox>(pref,"action");
     foreach(var index in new[]{1,2}){
         modeBox.SelectedIndex=index;
         Field<Button>(pref,"save").PerformClick();Application.DoEvents();
         Need(pref.Visible && Field<Label>(pref,"status").Text.Contains("No confirmation") &&
             LocalSessionPolicy.Read()==priorPolicy,"no Hello verification must preserve original settings");
     }
     modeBox.SelectedIndex=0;
     Field<CheckBox>(pref,"key").Checked=true;
     Field<Button>(pref,"save").PerformClick();Application.DoEvents();
     Need(pref.Visible && LocalSessionPolicy.Read()==priorPolicy,"Boss Key cannot enable without Hello");
     Field<CheckBox>(pref,"key").Checked=false;
     Field<CheckBox>(pref,"exit").Checked=true;
     Field<Button>(pref,"save").PerformClick();Application.DoEvents();
     Need(LocalSessionPolicy.Read() is {BossMode:true,BossKey:false,ConfirmBossExit:true},"Boss Mode alone available");
     priorPolicy.Save();
     Console.WriteLine("PASS Boss Mode alone available without Hello, Boss Key requires verification");
     pref.Close();
 }
 using(var request=Window("SessionLoginWindow",false)){
     request.Show();Application.DoEvents();
     Field<Button>(request,"verify").PerformClick();Application.DoEvents();
     Need(request.Visible && request.DialogResult!=DialogResult.OK &&
          Field<Label>(request,"status").Text.Contains("No confirmation"),"unconfirmed standard login");
     request.Close();
 }
 Console.WriteLine("PASS standard profile defaults off and unavailable verifier refuses enablement and unlock");
 // Always start this isolated scenario with local examples enabled. Previous
 // denial scenarios deliberately leave this synthetic profile locked down.
 new AiPreferences(true,false).Save();
 string path=Path.Combine(Storage.Root,"demo-data.bin");
 File.WriteAllBytes(path,new byte[]{1,3,5,7});
 var job=new DownloadItem("download-demo","https://example.invalid/file","example.invalid"){
  Kind="http",File=path,OwnedOutput=true,Status="Finished",CompletedAt=DateTimeOffset.UtcNow,Bytes=4,Total=4};

 var pathAudio=Path.Combine(Storage.Root,"Band - Song.wav");
 using(var wave=new BinaryWriter(File.Create(pathAudio))){
 wave.Write(Encoding.ASCII.GetBytes("RIFF"));wave.Write(16036);wave.Write(Encoding.ASCII.GetBytes("WAVEfmt "));wave.Write(16);wave.Write((short)1);wave.Write((short)1);wave.Write(8000);wave.Write(8000);wave.Write((short)1);wave.Write((short)8);
 wave.Write(Encoding.ASCII.GetBytes("data"));wave.Write(16000);wave.Write(Enumerable.Repeat((byte)128,16000).ToArray());
 }
 var audio=new DownloadItem("song","https://example.invalid/audio","example.invalid"){
  Kind="http",File=pathAudio,OwnedOutput=true,Status="Finished",Bytes=16044,Total=16044,SearchDetails=new(){Artist="Band",Album="List"}};
 var words=Path.Combine(Storage.Root,"Song.lrc");
 File.WriteAllText(words,"[ti:Song]\n[ar:Band]\n[al:List]\n[00:00.00]First\n[00:01.00]Second");
 var lyrics=new DownloadItem("songlyrics","https://example.invalid/lyrics","example.invalid"){Kind="http",File=words,OwnedOutput=true,Status="Finished"};
 DownloadItem Conflict(string id){
    var target=id+"-original.bin";
    string incoming=Path.Combine(Storage.Root,".dna-"+id+".part");
    File.WriteAllText(Path.Combine(Storage.Root,target),"old");
    File.WriteAllText(incoming,"new");
    return new DownloadItem(id,"https://example.invalid/"+id,"example.invalid"){
      Kind="http",File=incoming,PendingOutputName=target,Status="Conflict",Bytes=3,Total=3};
 }
 var deferred=Conflict("defer");
 var keepBoth=Conflict("rename");
 var discard=Conflict("skip");
 var overwrite=Conflict("replace");
 var transferJob=new DownloadItem("transfer","https://example.invalid/pending","example.invalid"){
    Kind="http",Status="Waiting",RequiredRoute="blocked"};
 Storage.Save(new State{Profiles=[
      new Profile("blocked","Secret-Profile-Zero","socks5","socks5://192.0.2.11:9091"),
      new Profile("protected-1","Secret-Profile-One","https","https://192.0.2.12:9092"),
      new Profile("protected-2","Secret-Profile-Two","https","https://192.0.2.13:9093")],Settings=new(){Folder=Storage.Root,Parallel=1,ProbeIntervalMinutes=0,SpeedProbeIntervalMinutes=0,
            IdleServiceProbeMinutes=0,LauncherDownloadPool=false},
            TorrentTrackerDefaultsSeeded=true,TorrentTrackerExtraSourcesSeeded=true,ProbeScheduleMigrated=true,Jobs=[job,audio,lyrics,deferred,keepBoth,discard,overwrite,transferJob], TaskEventSequence=2, TaskEvents=[new(1,"song","finished","finished","http",DateTimeOffset.UtcNow),new(2,"song","shared","finished","http",DateTimeOffset.UtcNow)]});
 var engine=new Engine(false,false,offlineFixture:true);
 try {


 Type lookType=asm.GetType("DesktopAppearance",true);
 var save=lookType.GetMethod("Save",BindingFlags.Static|BindingFlags.Public|BindingFlags.NonPublic);
 var current=lookType.GetProperty("Current",BindingFlags.Static|BindingFlags.Public|BindingFlags.NonPublic);
 Type contrast=asm.GetType("DesktopContrast",true);
 double Ratio(System.Drawing.Color a,System.Drawing.Color b)=>(double)contrast.GetMethod("Ratio",
     BindingFlags.Static|BindingFlags.NonPublic).Invoke(null,new object[]{a,b});
 System.Collections.Generic.IEnumerable<Control> Tree(Control c){
    foreach(Control x in c.Controls) {
       yield return x;
       if(x is ContainerControl && x is not Form || x is ListBox || x is ListView || x is ComboBox)continue;
       foreach(var t in Tree(x))yield return t;
    }
 }
 var ctrlFlags=BindingFlags.Instance|BindingFlags.NonPublic;
 KeyEventArgs Key(Form form,Keys k){
    var e=new KeyEventArgs(k);
    typeof(Control).GetMethod("OnKeyDown",ctrlFlags).Invoke(form,new object[]{e});Application.DoEvents();
    return e;
 }
 bool PadKey(Form form,ushort key)=>(bool)asm.GetType("ControllerNavigation").GetMethod("Dispatch",BindingFlags.Static|BindingFlags.NonPublic).Invoke(null,new object[]{form,key});
 void Tab(Form form,bool back){
    typeof(Form).GetMethod("ProcessDialogKey",ctrlFlags).Invoke(form,new object[]{Keys.Tab|(back?Keys.Shift:Keys.None)});
    Application.DoEvents();
 }
 int controls=0,cycles=0;
 void Cycle(Form form,Control[] targets){
    var active=targets.Where(c=>c.Enabled && c.TabStop && c.CanSelect).ToArray();
    if(active.Length<2)return;
    foreach(bool backwards in new[]{false,true}){
        active[0].Select();active[0].Focus();Application.DoEvents();
        var found=new System.Collections.Generic.HashSet<Control>();
        for(int i=0;i<targets.Length+4;i++){
            var item=active.SingleOrDefault(c=>c.ContainsFocus);
            if(item==active[0] && found.Count!=0)break;
            if(item!=null)found.Add(item);
            Tab(form,backwards);
            Application.DoEvents();
        }
        Need(found.Count==active.Length && active[0].ContainsFocus,form.GetType().Name+
             " Tab back="+backwards+" missing "+string.Join(", ",active.Except(found).Select(x=>x.Name))+" active="+form.ActiveControl?.Name);
        cycles++;
    }
 }
 void ReadSnapshot(Form owner,Control initial){
    initial.Select();initial.Focus();Application.DoEvents();
    var live=Tree(owner).OfType<Label>().First(l=>l.AccessibleRole==AccessibleRole.StatusBar);
    var snapshot=live.AccessibleName;
    Need(!string.IsNullOrEmpty(live.Text) && snapshot.Contains(live.Text),"initial live status");
    using var watch=new System.Windows.Forms.Timer{Interval=80};
    bool read=false;
    watch.Tick+=(_,_)=>{
       watch.Stop();
       var dialog=Application.OpenForms.Cast<Form>().Single(x=>x.GetType().Name=="ReadingWindow");
       try{
          var view=(TextBox)dialog.Controls.Find("readingText",true).Single();
          live.Text="In the meantime, changed";
          read=view.Focused && view.ReadOnly && view.Text==snapshot && live.AccessibleName.Contains(live.Text);
       }finally{dialog.Close();}
    };
    watch.Start();
    Need(Key(owner,Keys.Control|Keys.Shift|Keys.I).Handled && read,"read status snapshot");
    Need(initial.ContainsFocus,"reader focus restoration");
 }
 var targetMap=DesktopGuide.Map();
 void MapTargets(Form f){
    var map=targetMap.Single(m=>m.Screen==f.GetType().Name);
    foreach(var target in map.Targets){
        var found=f.Controls.Find(target.Id,true);
        Need(found.Length==1,"UI target "+map.Screen+" "+target.Id+" "+found.Length);
        var c=found.Single();
        bool role=target.Role switch{
            "text"=>c is TextBoxBase,
            "datetime"=>c is DateTimePicker,
            "password"=>c is TextBox {UseSystemPasswordChar:true},
            "list"=>c is ListBox,
            "table"=>c is ListView or DataGridView,
            "button"=>c is Button,
            "checkbox"=>c is CheckBox,
            "number"=>c is NumericUpDown,
            "choice"=>c is ComboBox,
            "label" or "status"=>c is Label,
            "group"=>c is Panel,
            "image"=>(c is Panel or PictureBox) && c.AccessibleRole==AccessibleRole.Graphic,
            "slider"=>c is TrackBar,
            _=>false
        };
        Need(role,"UI target role "+map.Screen+" "+target.Id);
    }
 }
 bool recordedScale=false;
 void Inspect(Form f){
    f.Show(); Application.DoEvents();
    if(!recordedScale){
        recordedScale=true;
        Console.WriteLine("First window "+f.GetType().Name+" DPI="+f.DeviceDpi+" work="+Screen.FromControl(f).WorkingArea);
    }
    if(Environment.GetEnvironmentVariable("NARROW")=="yes"){
        f.Size=new System.Drawing.Size(524,419);Application.DoEvents();
    }
    Need(!f.IsDisposed,f.Name+" closed");MapTargets(f);
    var scope=Tree(f).Where(c=>c.Visible && c is ButtonBase or TextBoxBase or ComboBox or TrackBar or ListBox or ListView or DataGridView or DateTimePicker or NumericUpDown).ToArray();
    Need(scope.Length>0,"scope");
    Cycle(f,scope);
    foreach(var c in scope){
        string id=f.GetType().Name+"."+c.Name+" "+c.GetType().Name;
        Need(c.Name.Length>0 && !string.IsNullOrWhiteSpace(c.AccessibilityObject.Name),id+" no name");
        Need(c.AccessibilityObject.Role!=AccessibleRole.None,id+" role");
        Need(c.Width>4 && c.Height>4,id+" too small "+c.Bounds);
        if(!c.Enabled || !c.TabStop)continue;
        c.Select();c.Focus();Application.DoEvents();Need(c.ContainsFocus,id+" could not focus "+c.Bounds+" selected="+f.ActiveControl?.Name+" can="+c.CanFocus);
        Application.DoEvents();
        var screen=f.RectangleToScreen(f.ClientRectangle);
        var box=c.RectangleToScreen(c.ClientRectangle);
        if(!screen.IntersectsWith(box)){for(var par=c;par!=null;par=par.Parent)Console.WriteLine("parent "+par.Name+" "+par.Bounds+" "+par.DisplayRectangle+" "+(par as ScrollableControl)?.AutoScrollPosition);}
        Need(screen.IntersectsWith(box),id+" hidden "+box+" "+screen);
        var viewport=Tree(f).FirstOrDefault(w=>w.Name=="readingViewport");
        var interior=viewport==null?screen:viewport.RectangleToScreen(viewport.ClientRectangle);
        if(box.Width<=interior.Width-10 && box.Height<=interior.Height-10)
             Need(interior.Contains(box),id+" focus clipped "+box+" by "+interior);
        if(c is ButtonBase || c is ListBox || c is TextBoxBase)Need(Ratio(c.ForeColor,c.BackColor)>=4.5,id+" contrast");
        if(c is Button button){
            var needed=TextRenderer.MeasureText(button.Text,button.Font);
            Need(needed.Width<=button.Width+4 && needed.Height<=button.Height,id+" clipped "+needed+" "+button.Size);
        }
        controls++;
    }
 }
 T Find<T>(Form form,string id) where T:Control=>(T)form.Controls.Find(id,true).Single();
 void Click(Form form,string id){
    var button=Find<Button>(form,id);
    Need(button.Enabled && button.Visible,"not available "+id);
    button.PerformClick(); Application.DoEvents();
 }
 var drafts=engine.PrepareDownloads([new("https://alpha.invalid/one.pdf?private=secret-2581"),
            new("https://beta.invalid/two.pdf"),new("https://beta.invalid/three.txt")],default).GetAwaiter().GetResult();
 var files=new TorrentFileList("fixture",[new(8,"Disc A/report.pdf",500),new(2,"Disc B/report.pdf",2048),new(5,"Disc B/notes.txt",524)]);
 engine.UpdateMediaSidecar("song",new("lyrics",SourceId:"songlyrics"));
 for(int i=0;i<4;i++){
   int scale=new[]{100,125,150,200}[i];
   using(var dialog=Window("AccessibilityWindow")){
    Inspect(dialog);
    Field<ComboBox>(dialog,"text").SelectedIndex=i;
    Field<ComboBox>(dialog,"captions").SelectedIndex=i;
    Field<CheckBox>(dialog,"controller").Checked=true;
    Field<CheckBox>(dialog,"focus").Checked=i>0;
    Field<CheckBox>(dialog,"motion").Checked=i>0;
    Field<CheckBox>(dialog,"touch").Checked=i>=2;
    Field<CheckBox>(dialog,"contrast").Checked=i==1 || i==3;
    var result=dialog.GetType().GetProperty("Result",binding).GetValue(dialog);
    save.Invoke(null,new object[]{result});dialog.Close();
    lookType.GetMethod("Load",BindingFlags.NonPublic|BindingFlags.Static).Invoke(null,null);
    Need((int)lookType.GetProperty("TextPercent",binding).GetValue(current.GetValue(null))==scale,"scale");
   }
   using(var w=Window("InputCheckWindow")){
       Inspect(w);
       var target=(Button)w.Controls.Find("inputTry",true).Single();
       var result=(Label)w.Controls.Find("inputResult",true).Single();
       var stamp=(Label)w.Controls.Find("inputDisplay",true).Single();
       Need(stamp.Text.Contains("DPI") && stamp.Text.Contains("Monitorwechsel 0"),"display measurement");
       target.PerformClick();Application.DoEvents();
       Need(result.Text.Contains("Without specifying the appliance"),"UI automation was reported as hardware");
       ((Button)w.Controls.Find("inputReset",true).Single()).PerformClick();Application.DoEvents();
       Need(target.Focused && result.Text.Contains("Not yet"),"input reset focus");
       w.Close();
       Console.WriteLine("PASS input check "+scale+"%, neutral automated action, reset, DPI and focus");
   }
   using(var w=Window("FileReviewWindow",engine,job)){
       Inspect(w);
       var digest=Find<TextBox>(w,"reviewDigest");
       var reference=Find<TextBox>(w,"reviewExpected");
       var comparison=Find<Label>(w,"reviewComparison");
       Need(digest.TextLength==0 && digest.ReadOnly,"auto hash");
       reference.Text="123";
       Need(comparison.Text.Contains("64"),"malformed reference");
       var known=Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));
       reference.Text=known;
       Need(comparison.Text.Contains("First"),"missing digest");
       Click(w,"reviewHash");
       for(int n=0;n<100 && digest.TextLength==0;n++){Application.DoEvents();System.Threading.Thread.Sleep(20);}
       Need(digest.Text.Equals(known,StringComparison.OrdinalIgnoreCase) && comparison.Text.Contains("Consensus"),
           "local sha "+Find<Label>(w,"reviewStatus").Text);
       reference.Text=new string('0',64);
       Need(comparison.Text.Contains("Derogation") && engine.TaskDetails(job.Id).ExpectedChecksum==null,"reference changed job");
       reference.Text="sha256:"+known.ToLowerInvariant();
       Need(comparison.Text.Contains("Consensus") && Find<Label>(w,"reviewScanResult").Text=="Not yet tested"
            && Find<Label>(w,"reviewReportResult").Text=="Not yet tested","unexpected external evidence");
       w.Close();
   }
   using(var w=Window("DeliveryWindow",engine)){
       Inspect(w);
       var pages=Field<TabControl>(w,"tabs");
       var channelMode=Find<ComboBox>(w,"chatMode");
       var draft=Find<TextBox>(w,"chatInput");
       var history=Find<ListView>(w,"chatHistory");
       var pause=Find<CheckBox>(w,"chatFreeze");
       var dest=Find<Button>(w,"chatDestinations");
       bool running=engine.DeliveryRunning();
       Need(!running && channelMode.SelectedIndex==1 && !dest.Enabled,"offline chat default");
       if(!pause.Checked)Need(Key(w,Keys.Control|Keys.Shift|Keys.H).Handled && pause.Checked,"freeze chat");
       Need(Key(w,Keys.Control|Keys.L).Handled && draft.Focused,"focus local note");
       draft.Text="Note A "+scale;
       draft.AppendText(" private");
       channelMode.SelectedIndex=0;
       Need(draft.TextLength==0 && !draft.CanUndo && !draft.Enabled && dest.Enabled,"private draft crossed scopes");
       draft.Text="Draft B";
       for(int k=0;k<2;k++){
          dest.Focus();
          Click(w,"chatDestinations");
          var popup=Field<ContextMenuStrip>(w,"targetMenu");
          Need(popup!=null && popup.Visible,"destinations menu visible");
          popup.Close();
          Application.DoEvents();
       }
       channelMode.SelectedIndex=1;
       Need(draft.Text=="Note A "+scale+" private" && !draft.CanUndo,"restore local draft");
       int number=engine.DeliveryMessages().Length;
       Click(w,"chatSend");
       var note=engine.DeliveryMessages().Last();
       Need(note.Kind=="local-note" && !note.Public && note.Delivery.Length==0 && engine.DeliveryMessages().Length==number+1,"local-only chat");
       channelMode.SelectedIndex=0;Need(draft.Text=="Draft B","public draft restoration");
       channelMode.SelectedIndex=1;Need(draft.TextLength==0,"clear local draft");
       string hiddenNote="Hidden "+Guid.NewGuid().ToString("N");
       engine.SaveLocalCommunityNote(hiddenNote);
       Application.DoEvents();
       Need(!history.Items.Cast<ListViewItem>().Any(v=>v.SubItems[3].Text==hiddenNote),"frozen view");
       Need(Key(w,Keys.F5).Handled && pause.Checked && Key(w,Keys.Control|Keys.Shift|Keys.L).Handled && history.Focused &&
           history.SelectedItems.Count==1 && history.SelectedItems[0].SubItems[3].Text==hiddenNote,"snapshot refresh");
       engine.SaveLocalCommunityNote("After "+scale);
       Key(w,Keys.F5);
       Need(history.SelectedItems[0].SubItems[3].Text==hiddenNote && !engine.DeliveryRunning(),"anchor changed");
       for(int page=1;page<5;page++){
           pages.SelectedIndex=page;Application.DoEvents();
           Inspect(w);
       }
       w.Close();
   }
   Console.WriteLine("OK five chat pages, menu twice, separate drafts, local notes, frozen display and current selection "+scale+"%");
   var planned=new ContentExportResult("demo","sample",true,["manifest.json","Inhalt.par2"],[],[],351){
       Recovery=new RecoveryEstimate(true,true,1,5,1,128,33554432,1,"")};
   using(var w=Window("ExportReviewWindow",planned,"all",true)){
       Inspect(w);
       var content=Find<TextBox>(w,"exportFiles");
       Need(content.ReadOnly && content.Text.Contains("manifest.json") && content.Text.Contains("Shares"),"export scope");
       Need(Find<Button>(w,"exportWrite").Enabled && Find<Button>(w,"exportSkip").Enabled,"export ready");
       Find<CheckBox>(w,"exportOpen").Checked=false;
       Click(w,"exportSkip");
       Need(w.DialogResult==DialogResult.Retry,"recheck without recovery");
       w.Close();
   }
   using(var w=Window("ExportReviewWindow",planned with {Recovery=planned.Recovery with {FreeBytes=0}},"par2",false)){
       Inspect(w);
       Need(!Find<Button>(w,"exportWrite").Enabled && !Find<Button>(w,"exportSkip").Enabled && !Find<CheckBox>(w,"exportOpen").Checked,"PAR2 space guard");
       Need(PadKey(w,8192) && w.DialogResult==DialogResult.Cancel,"cancel export");
       w.Close();
   }
   Console.WriteLine("OK local export scope, retry, storage refusal and cancel "+scale+"%");
   using(var w=Window("ReleaseReviewWindow","Test result missing.")){
       Inspect(w);
       Need(w.AcceptButton==null && Find<TextBox>(w,"releaseReason").ReadOnly,"release guard");
       Find<Button>(w,"releaseOnce").Focus();
       Need(!PadKey(w,4096) && w.DialogResult==DialogResult.None,"controller cannot confirm release");
       Need(PadKey(w,8192) && w.DialogResult==DialogResult.Cancel,"controller rejection");
       w.Close();
   }
   Console.WriteLine("OK local hash only, supplied reference, mismatch, reject release "+scale+"%");
   using(var w=Window("TaskControlWindow",engine,transferJob.Id)){
      Inspect(w);
      var rows=Find<ListView>(w,"transferRoutes");
      var statusLine=Find<Label>(w,"transferState");
      var assign=Find<Button>(w,"transferAssign");
      var resume=Find<Button>(w,"transferResume");
      var filter=Find<TextBox>(w,"transferFilter");
      Need(Find<Button>(w,"transferPause").Enabled && !resume.Enabled && !assign.Enabled,"no running route change");
      Click(w,"transferPause");
      var preview=engine.TaskRoutes(new(transferJob.Id));
      var wire=JsonSerializer.Serialize(preview,Storage.Json);
      Need(!wire.Contains("Secret-Profile") && !wire.Contains("192.0.2") && !wire.Contains("protected-1"),"private route response");
      Need(preview.Editable && preview.Options.Count(x=>x.Eligible)==2,"test routes "+wire);
      if(i==0){
          Need(preview.Assignment=="unavailable" && !resume.Enabled,"offline warning");
          try{engine.TaskRoutes(new(transferJob.Id,preview.Revision,preview.Options.Single(x=>x.Offline).Key));throw new Exception("offline route accepted");}
          catch(FormatException){}
      }
      Need(Key(w,Keys.Control|Keys.F).Handled && filter.Focused,"transfer filter");
      string next=i%2==0?"One":"Two";
      filter.Text=next;
      Need(rows.Items.Count==1 && Key(w,Keys.F3).Handled && rows.SelectedItems.Count==1 && assign.Enabled && !resume.Enabled,"change preview");
      Click(w,"transferAssign");
      Need(engine.TaskDetails(transferJob.Id).RequiredRouteId==(i%2==0?"protected-1":"protected-2")
          && engine.TaskDetails(transferJob.Id).Task.Status=="paused" && resume.Enabled,"paused route assignment");
      Need(!statusLine.AccessibleName.Contains("Secret-Profile") && !assign.Enabled,"safe status");
      try{engine.TaskRoutes(new(transferJob.Id,preview.Revision,preview.Options[0].Key));throw new Exception("stale route accepted");}
      catch(FormatException){}
      Click(w,"transferResume");
      Need(engine.TaskDetails(transferJob.Id).Task.Status=="waiting","return to offline queue");
      w.Close();
   }
   Console.WriteLine("OK pause, unavailable route, stale change rejected, saved and resumed "+scale+"%");
   var providers=new SearchSourceOption[]{new("one","One","BitTorrent"),new("index","Public","Usenet"),new("two","Two","Usenet")};
   var sites=new System.Collections.Generic.Dictionary<string,PublicNzbIndexer>{{"index",new("public","Public","https://example.invalid/",false)}};
   using(var w=Window("SourcePickerWindow",providers,sites,new Func<SearchSourceOption,bool>(_=>true))){
      Inspect(w);
      var list=Find<CheckedListBox>(w,"sourcesList");
      var network=Find<ComboBox>(w,"sourcesNetwork");
      var allow=Find<CheckBox>(w,"sourcesAllow");
      var label=Find<Label>(w,"sourcesCount");
      bool Includes(string code)=>(bool)w.GetType().GetMethod("Includes",binding).Invoke(w,new[]{code});
      var saved=(System.Collections.Generic.IReadOnlyDictionary<string,bool>)w.GetType().GetProperty("Changes",binding).GetValue(w);
      Need(!Includes("index") && Includes("one") && Includes("two"),"source initial selection");
      network.SelectedItem="Usenet";Application.DoEvents();
      Need(list.Items.Count==2 && label.Text.Contains("1 is hidden."),"sources filtered "+label.Text);
      Click(w,"sourcesClear");Need(!Includes("two") && Includes("one") && saved.Count==0,"tab only");
      Click(w,"sourcesSelect");Need(!Includes("index") && Includes("two") && saved.Count==0,"group preserves disabled");
      list.SelectedIndex=0;
      Need(allow.Enabled && !allow.Checked,"public source setting");
      list.Focus();Need(PadKey(w,4096) && !Includes("index"),"disabled guard");
      allow.Checked=true;
      Need(Includes("index") && saved["public"] && !sites["index"].Enabled,"stage enable");
      list.Focus();
      Need(Key(w,Keys.Control|Keys.Space).Handled && !Includes("index") && saved["public"],"separate tab selection");
      Need(Key(w,Keys.Control|Keys.Z).Handled && Includes("index"),"undo tab");
      Click(w,"sourcesCancel");
      Need(!sites["index"].Enabled && w.DialogResult==DialogResult.Cancel,"cancel source edits");
      w.Close();
   }
   SearchSourceUpdate[] updates=[new(new("s1","One",SearchSourcePhase.Completed,1)),
      new(new("s2","Two",SearchSourcePhase.Failed,0,Errors:["fixture message"]))];
   using(var w=Window("SearchSourceWindow",new Func<SearchSourceUpdate[]>(()=>updates),new Func<bool>(()=>true),new Func<SearchHit,bool>(_=>true))){
      Inspect(w);
      var list=Find<ListView>(w,"sourceStates");var retry=Find<Button>(w,"sourceRetry");
      var freeze=Find<CheckBox>(w,"sourcePause");
      Need(freeze.Checked==(i>0),"respect reduced motion");
      list.Items[1].Selected=true;list.Items[1].Focused=true;
      Need(retry.Enabled,"retry choice");
      if(!freeze.Checked)Key(w,Keys.Control|Keys.Shift|Keys.H);
      Need(freeze.Checked,"freeze sources");
      updates=[new(new("s2","Two",SearchSourcePhase.Completed,4)),new(new("s3","Third",SearchSourcePhase.Running,0))];
      Click(w,"sourceRetry");
      Need(w.DialogResult==DialogResult.None && !retry.Enabled && list.SelectedItems.Count==1 &&
          list.SelectedItems[0].Name=="s2" && list.Items["s1"]==null,"stale retry prevented");
      updates=[];
      Need(Key(w,Keys.F5).Handled && list.Items.Count==0 && !retry.Enabled,"purge stale source");
      w.Close();
   }
   Console.WriteLine("OK public indexer, tab choices, stale retry, reduce motion "+scale+"%");
   if(i==0 || i==3){
      var makePreview=typeof(Engine).GetMethod("CreateReviewedNzbDraft",BindingFlags.NonPublic|BindingFlags.Static);
      DownloadDraft Fixture(string route,string body,int minutes){
          var at=DateTimeOffset.UtcNow.AddMinutes(minutes-10);
          byte[] data=Encoding.UTF8.GetBytes("<nzb><file subject='demo.bin' poster='lab'><groups><group>alt.test</group></groups><segments><segment number='1' bytes='1'>"+body+"@example.invalid</segment></segments></file></nzb>");
          return (DownloadDraft)makePreview.Invoke(null,new object[]{data,"demo.nzb",new NzbMetadataAcquisition("demo","example.invalid","fixed",null,at),
              new Service("demo","newznab","https://example.invalid/","",""),route,at.AddMinutes(10),null});
      }
      var prior=Fixture("one","A",-1);
      prior.SetClassification("music",new[]{"tag"});
      using(var w=Window("DownloadIntakeWindow",engine,new[]{prior},null,null,null,false)){
          int calls=0;
          Func<string,System.Threading.CancellationToken,System.Threading.Tasks.Task<DownloadDraft>> renew=(digest,token)=>{
              Need(digest==prior.NzbManifest.ContentSha256,"missing prior digest");
              calls++;
              return System.Threading.Tasks.Task.FromResult(calls switch{1=>Fixture("one","B",9),2=>Fixture("two","A",9),_=>Fixture("one","A",9)});
          };
          w.GetType().GetProperty("RenewPreview",binding).SetValue(w,renew);
          Inspect(w);
          var selectedCount=Find<Label>(w,"intakeCount");
          var submit=Find<Button>(w,"intakeQueue");
          Need(calls==0 && selectedCount.Text.Contains("abgelaufen") && !submit.Enabled,"expired row committed or auto-fetched");
          Click(w,"intakeRenew");
          Need(!submit.Enabled && prior.NzbReviewExpiresAt<DateTimeOffset.UtcNow,"changed metadata renewed");
          Click(w,"intakeRenew");
          Need(!submit.Enabled && prior.NzbReviewExpiresAt<DateTimeOffset.UtcNow,"changed route renewed");
          Click(w,"intakeRenew");
          Need(calls==3 && prior.NzbReviewExpiresAt>DateTimeOffset.UtcNow && prior.Tags.Contains("tag") &&
               selectedCount.Text.Contains("Validity") && w.DialogResult==DialogResult.None,"renewal draft changes");
          w.Close();
      }
      Console.WriteLine("OK expired NZB preview, changed bytes and route refused, manual renewal preserves tags with no automatic start");
   }
   using(var w=Window("DownloadIntakeWindow",engine,drafts,null,null,null,false)){
      Inspect(w);
      var grid=Find<DataGridView>(w,"intakeRows");
      var term=Find<TextBox>(w,"intakeFind");
      var badge=Find<Label>(w,"intakeCount");
      Need(grid.Height>=grid.RowTemplate.Height*2 && grid.RowTemplate.Height>grid.Font.Height,"grid height "+grid.Height);
      Need(Ratio(grid.DefaultCellStyle.SelectionForeColor,grid.DefaultCellStyle.SelectionBackColor)>=4.5,"grid selection");
      foreach(DataGridViewRow row in grid.Rows)
        Need(Ratio(row.DefaultCellStyle.ForeColor,grid.DefaultCellStyle.BackColor)>=4.5,"grid row");
      Need(Key(w,Keys.Control|Keys.F).Handled && term.Focused,"find intake");
      term.Text="absent";
      Need(grid.CurrentCell==null && badge.Text.Contains("3 is hidden."),"empty intake filter");
      Need(!Key(w,Keys.Control|Keys.A).Handled && !Key(w,Keys.Control|Keys.Z).Handled,"editor keys");
      term.Text=".pdf";
      Need(grid.CurrentCell.RowIndex==0 && Key(w,Keys.Enter).Handled && grid.Focused,"current intake");
      Need(Key(w,Keys.Control|Keys.Shift|Keys.A).Handled && badge.Text.Contains("1 selected") && badge.Text.Contains("1 is hidden."),"clear only visible");
      Need(Key(w,Keys.Control|Keys.Z).Handled && badge.Text.Contains("3 selected"),"undo clear");
      Need(Key(w,Keys.F3).Handled && grid.CurrentCell.RowIndex==1,"next intake");
      Need(Key(w,Keys.Shift|Keys.F3).Handled && grid.CurrentCell.RowIndex==0,"previous intake");
      Need(PadKey(w,2) && grid.CurrentCell.RowIndex==1 && PadKey(w,4096) && badge.Text.Contains("2 selected"),"pad check");
      Need(Key(w,Keys.Control|Keys.Space).Handled && badge.Text.Contains("3 selected"),"toggle intake");
      Find<Button>(w,"intakeClearHidden").Focus();
      Click(w,"intakeClearHidden");
      Need(Find<Button>(w,"intakeUndo").Focused,"intake clear hidden focus");
      Need(!badge.Text.Contains("ausgeblendet") && !((bool)grid.Rows[2].Cells[5].Value),"clear hidden");
      Click(w,"intakeUndo");
      Need(badge.Text.Contains("1 is hidden."),"restore hidden");
      Key(w,Keys.Control|Keys.F);
      Need(Key(w,Keys.Escape).Handled && grid.Focused && badge.Text.Contains("3 of 3 visible") && grid.Rows.Cast<DataGridViewRow>().All(r=>r.Visible),"reset intake "+badge.Text);
      Need(Key(w,Keys.F6).Handled && !grid.ContainsFocus && Key(w,Keys.Shift|Keys.F6).Handled && grid.ContainsFocus,"intake areas");
      Need(!badge.AccessibleName.Contains("secret-2581") && !badge.AccessibleName.Contains("alpha.invalid"),"summary disclosure");
      Need(PadKey(w,8192) && w.DialogResult==DialogResult.Cancel,"intake cancel");
      w.Close();
   }
   using(var w=Window("PackageOptionsWindow",engine,drafts[0],null,new DownloadBatchOptions(StartPaused:true),null)){
      Inspect(w);
      var start=Find<DateTimePicker>(w,"packageTime");
      var name=Find<TextBox>(w,"packageName");
      var limit=Find<TextBox>(w,"packageRate");
      var noticeLabel=Find<Label>(w,"packageStatus");
      var apply=Find<Button>(w,"packageApply");
      name.Text="probe-name";
      limit.Text="x";
      Need(!start.Checked && !apply.Enabled && noticeLabel.Text.Contains("KiB/s"),"invalid rate "+noticeLabel.Text);
      limit.Text="34";
      Find<ComboBox>(w,"packageConflict").SelectedIndex=2;
      Need(apply.Enabled && noticeLabel.Text.Contains("nachfragen") && !noticeLabel.AccessibleName.Contains("probe-name"),"package noticeLabel "+noticeLabel.Text);
      name.Focus();
      Need(Key(w,Keys.F6).Handled && Find<TextBox>(w,"packagePattern").Focused,"package areas");
      Click(w,"packageApply");
      var result=(DownloadBatchOptions)w.GetType().GetProperty("Options",binding).GetValue(w);
      Need(result.StartPaused && result.DownloadLimitKiB==34 && result.DestinationPolicy=="ask" && result.Package=="probe-name","preserve batch");
      w.Close();
   }
   using(var w=Window("ArchivePasswordsWindow",drafts[0])){
      Inspect(w);
      var input=Find<TextBox>(w,"archivePasswordValue");
      var noticeLabel=Find<Label>(w,"archivePasswordStatus");
      var entries=Find<ListBox>(w,"archivePasswordList");
      input.Focus();
      input.Text="secret-2581";
      Need(!Find<Button>(w,"archivePasswordSave").Enabled && !Key(w,Keys.Control|Keys.Shift|Keys.R).Handled,"draft password read guard");
      Click(w,"archivePasswordAdd");
      input.Text="other-fixture";Click(w,"archivePasswordAdd");
      input.Text="secret-2581";Click(w,"archivePasswordAdd");
      Need(input.TextLength==0 && entries.SelectedIndex==0 && entries.Items.Count==2 &&
          !entries.Items.Cast<string>().Any(x=>x.Contains("secret")||x.Contains("fixture")) &&
          !noticeLabel.AccessibleName.Contains("secret"),"concealed duplicate");
      Click(w,"archivePasswordRemove");
      Need(entries.Items.Count==1 && entries.Focused,"remove password");
      Click(w,"archivePasswordCancel");
      Need(drafts[0].ArchivePasswords().Length==0,"no change on cancel");
      w.Close();
   }
   Console.WriteLine("OK package, masked archive input, duplicate, cancel "+scale+"%");
   using(var w=Window("TorrentFilesWindow",files,new int[]{2,8})){
      Inspect(w);
      var list=Find<ListView>(w,"filesList");
      var term=Find<TextBox>(w,"filesFind");
      var badge=Find<Label>(w,"filesCount");
      var relative=Find<TextBox>(w,"filesPath");
      Need(list.Height>list.Font.Height*2 && relative.ReadOnly,"file space");
      Need(Key(w,Keys.Control|Keys.F).Handled && term.Focused,"find files");
      term.Text=@"Disc B\";
      Need(list.Items.Count==2 && badge.Text.Contains("1 is hidden.") && relative.Text=="Disc B/report.pdf","filename identity");
      Need(Key(w,Keys.Enter).Handled && list.Focused,"focus results");
      Need(Key(w,Keys.Control|Keys.Shift|Keys.A).Handled && badge.Text.Contains("500 B"),"preserve hidden bytes "+badge.Text);
      Find<Button>(w,"filesClearHidden").Focus();
      Click(w,"filesClearHidden");
      Need(Find<Button>(w,"filesUndo").Focused,"files clear hidden focus");
      Need(!Find<Button>(w,"filesApply").Enabled && badge.Text.Contains("0 B"),"zero blocked");
      Click(w,"filesUndo");Need(badge.Text.Contains("500 B"),"undo hidden");
      Need(Key(w,Keys.Control|Keys.A).Handled && badge.Text.Contains("3 KiB"),"sum across filter "+badge.Text);
      Need(Key(w,Keys.F3).Handled && relative.Text.EndsWith("notes.txt"),"cycle file");
      Need(PadKey(w,16384) && badge.Text.Contains("2 selected"),"pad file");
      Need(Key(w,Keys.Control|Keys.Z).Handled && badge.Text.Contains("3 selected"),"undo file");
      term.Text="missing";
      Need(list.Items.Count==0 && badge.Text.Contains("3 is hidden.") && relative.Text=="","no stale path");
      term.Text="Disc A";Click(w,"filesClear");
      Click(w,"filesApply");
      Need(((int[])w.GetType().GetProperty("Selected").GetValue(w)).SequenceEqual(new[]{2,5}),"original file IDs");
      w.Close();
   }
   using(var w=Window("DestinationConflictWindow",engine,deferred.Id)){
      Inspect(w);
      var dest=Find<TextBox>(w,"conflictPath");
      Need(dest.ReadOnly && Key(w,Keys.Control|Keys.L).Handled && dest.SelectedText.EndsWith("defer-original.bin"),"conflict path");
      foreach(string action in new[]{"Replace","Skip"}){
        Click(w,"conflict"+action);
        Need(Find<Button>(w,"conflictBack").Focused && !Find<Button>(w,"conflictKeep").Visible && w.AcceptButton==null,"unsafe default");
        Click(w,"conflictBack");
        Need(Find<Button>(w,"conflict"+action).Focused,"restore conflict focus");
      }
      Need(PadKey(w,8192) && w.DialogResult==DialogResult.Cancel,"conflict cancel");
      Need(engine.TaskDetails("defer").Task.Status=="conflict" && File.ReadAllText(deferred.File)=="new","defer lost");
      w.Close();
   }
   Console.WriteLine("OK intake, torrent files, conflict "+scale+"%, hidden choices, undo, controller, focus");
   foreach(string view in new[]{"DownloadSummaryWindow","DownloadDecisionWindow"}){
      string prefix=view=="DownloadSummaryWindow"?"summary":"decision";
      using var details=Window(view,engine,job.Id);
      Inspect(details);
      var info=(TextBox)details.Controls.Find(prefix+"Text",true).Single();
      var entry=(TextBox)details.Controls.Find(prefix+"Find",true).Single();
      var count=(Label)details.Controls.Find(prefix+"Hits",true).Single();
      info.Focus();
      Need(Key(details,Keys.Control|Keys.F).Handled && entry.Focused,"focus search");
      entry.Text=prefix=="summary"?"Protocol":"Account";
      Need(info.SelectedText.Equals(entry.Text,StringComparison.OrdinalIgnoreCase),"detail search "+prefix+" "+count.Text);
      info.Text="Place holders";
      Need(Key(details,Keys.F5).Handled && entry.TextLength>0 && info.SelectedText.Equals(entry.Text,StringComparison.OrdinalIgnoreCase),"manual refresh "+prefix+" "+count.Text);
      int first=info.SelectionStart;
      Need(Key(details,Keys.F3).Handled && Key(details,Keys.Shift|Keys.F3).Handled && info.SelectionStart==first,"cycle matches");
      Need(Key(details,Keys.Control|Keys.G).Handled && Key(details,Keys.Control|Keys.Shift|Keys.G).Handled && info.SelectionStart==first,"details second keybinding");
      entry.Text="notthere13984";
      Need(info.SelectionLength==0 && count.Text=="No hit" && !count.AccessibleName.Contains(entry.Text),"search privacy");
      Need(Key(details,Keys.Escape).Handled && entry.TextLength==0 && info.ContainsFocus,"return to details");
      if(prefix=="summary"){
          bool safe=false;
          using var snapshot=new System.Windows.Forms.Timer{Interval=60};
          snapshot.Tick+=(_,_)=>{
              snapshot.Stop();
              var read=Application.OpenForms.Cast<Form>().Single(f=>f.GetType().Name=="ReadingWindow");
              string message=Field<TextBox>(read,"text").Text;
              safe=message.Contains("Remaining time") && message.Contains("Measurement points") && !message.Contains("example.invalid") && !message.Contains("demo-data");
              read.Close();
          };
          snapshot.Start();Need(Key(details,Keys.Control|Keys.Shift|Keys.I).Handled && safe,"safe status");
      }
      details.Close();
   }
   using(var q=Window("ActionSearchWindow",engine)){
    q.ClientSize=new System.Drawing.Size(510,410);
    Inspect(q);
    var search=Field<TextBox>(q,"search");
    var entries=Field<ListBox>(q,"entries");
    search.Select();search.Focus();Application.DoEvents();Need(search.ContainsFocus,"search initial");
    Tab(q,false); Need(entries.Focused,"Tab from search "+q.ActiveControl?.Name);
    Tab(q,true); Need(search.Focused,"reverse Tab");
    Need(Key(q,Keys.F6).Handled && entries.Focused,"F6");
    Need(Key(q,Keys.F6|Keys.Shift).Handled && search.Focused,"reverse F6");
    ReadSnapshot(q,search);
    search.Text="Accessibility";Need(entries.Items.Count==1 && ((DesktopAction)entries.SelectedItem).Id=="accessibility","search");
    search.Text="How do I throttle the speed";
    Tree(q).OfType<Button>().Single(x=>x.Name=="actionSuggest").PerformClick();
    Need(entries.SelectedItem is DesktopAction {Id:"bandwidth"} && q.DialogResult==DialogResult.None,"suggestion and no activation");
    q.Close();
   }
   using(var a=Window("WindowsAiWindow")){
      Inspect(a);var ai=Field<ListBox>(a,"list");
      Need(ai.Items.Count==16,"AI catalogue");
      for(int n=0;n<ai.Items.Count;n++){
          ai.SelectedIndex=n;
          var feature=(AiFeature)ai.SelectedItem;
          Need(Field<TextBox>(a,"example").Text==feature.Example && feature.Example.Length>24 && Field<Button>(a,"demo").Enabled,"example "+feature.Id);
          if(feature.Id is "onnx-genai" or "phi-silica")
              Need(Field<Label>(a,"description").Text.Contains((feature.Id=="onnx-genai"?SignedPhi3.Installed:WindowsSilica.Installed) ?
                  "Module included" : "Model module missing"),"model availability");
          if(i==0){
            var make=a.GetType().GetMethod("MakeDemo",BindingFlags.NonPublic|BindingFlags.Static);
            using var sample=(Form)make.Invoke(null,new object[]{feature});
            sample.Show();Application.DoEvents();
            if(sample.GetType().Name=="TextLabWindow"){
                for(int t=0;t<500 && Field<Button>(sample,"cancel").Enabled;t++){Application.DoEvents();System.Threading.Thread.Sleep(10);}
                Need(Field<ListBox>(sample,"hits").Items.Count>0,"hits "+feature.Id);
                if(feature.Demo!="actions"){
                    Field<Button>(sample,"jump").PerformClick();
                    var doc=Field<TextBox>(sample,"input");
                    Need(doc.SelectedText.Length>0 && doc.ContainsFocus,"source selection");
                    if(feature.Demo=="ask")Need(doc.SelectedText.Contains("2 GB"),"answer reference");
                    if(feature.Demo=="find")Need(doc.ReadOnly && doc.SelectedText.Contains("SHA") && Field<ListBox>(sample,"hits").SelectedItem.ToString().StartsWith("2 · Prüfliste.md · Zeile 5"),"hash reference");
                    Field<TextBox>(sample,"query").Text="other";
                    Need(!Field<Button>(sample,"jump").Enabled && Field<ListBox>(sample,"hits").Items.Count==0,"stale");
                }
            }
            sample.Close();Application.DoEvents();
          }
          var expectedPrefix=(feature.Id=="onnx-genai" && SignedPhi3.Installed || feature.Id=="phi-silica" && WindowsSilica.Installed)?
              "Check model availability only when called. ":
              feature.Id is "onnx-genai" or "phi-silica"?
              "The model module is missing from this output, and the example uses local text search. ":"";
          Need(Field<Label>(a,"description").Text==expectedPrefix+feature.Detail,"feature detail "+feature.Id);
      }
      if(i==0){
          var verify=Tree(a).OfType<Button>().Single(x=>x.Name=="aiVerifyModels");
          verify.PerformClick();
          ai.SelectedIndex=0;
          for(int t=0;t<500 && verify.Text.Contains("abbrechen");t++){Application.DoEvents();System.Threading.Thread.Sleep(10);}
          Need(verify.Enabled && !verify.Text.Contains("abbrechen") && Field<Label>(a,"description").Text==((AiFeature)ai.SelectedItem).Detail,"model check after changing selection");
          Console.WriteLine("OK 16 AI examples opened, model check cancellation, text lookup, selection and stale result removal");
      }
      a.Close();
   }
   using(var crop=Window("PictureAreaWindow",new VisionFrame(40,24,new byte[40*24*4]))){
      Inspect(crop);
      Field<NumericUpDown>(crop,"x").Value=39;
      Field<NumericUpDown>(crop,"y").Value=23;
      Need(Field<NumericUpDown>(crop,"w").Value==1 && Field<NumericUpDown>(crop,"h").Value==1,"clip to final pixel");
      Field<ComboBox>(crop,"effect").SelectedIndex=2;
      Need(Field<NumericUpDown>(crop,"threshold").Enabled,"tolerance enabled");
      ((Button)crop.Controls.Find("areaAll",true).Single()).PerformClick();
      Need(Field<NumericUpDown>(crop,"w").Value==40 && Field<NumericUpDown>(crop,"h").Value==24,"area reset");
      crop.Close();
   }
   using(var comparison=Window("ComputeWindow")){
      Inspect(comparison);
      var output=Field<TextBox>(comparison,"output");
      Need(output.TextLength==0,"no auto diagnostic");
      var devices=Field<ComboBox>(comparison,"choice");
      var compare=Field<Button>(comparison,"start");
      compare.PerformClick();
      for(int n=0;n<750 && !compare.Enabled;n++){Application.DoEvents();System.Threading.Thread.Sleep(10);}
      Need(compare.Enabled && output.Text.Contains("288 × 192") && output.Text.Contains("Windows ML") && output.Text.Contains("Calculation path CPU"),"explicit comparison "+output.Text);
      if(i==0)Console.WriteLine("OK compare "+output.Text.Replace("\r\n"," "));
      devices.SelectedIndex=1;
      Need(output.TextLength==0,"choice invalidation");
      if(i==0){
         compare.PerformClick();
         for(int n=0;n<1400 && !compare.Enabled;n++){Application.DoEvents();System.Threading.Thread.Sleep(10);}
         Need(compare.Enabled && output.Text.Contains("Windows ML · DirectX") &&
             (output.Text.Contains("is not available here") || output.Text.Contains("DirectX with a computing path") ||
             output.Text.Contains("Computational path adapter unknown")),"DirectX outcome "+output.Text);
         Console.WriteLine("OK compare "+output.Text.Replace("\r\n"," "));
      }
      comparison.Close();
   }
   using(var motion=Window("MotionWindow")){
      Inspect(motion);
      var play=Field<Button>(motion,"play");
      var seek=Field<TrackBar>(motion,"timeline");
      var timer=Field<System.Windows.Forms.Timer>(motion,"clockTick");
      Field<Button>(motion,"run").PerformClick();
      for(int n=0;n<700 && !play.Enabled;n++){Application.DoEvents();System.Threading.Thread.Sleep(10);}
      Need(play.Enabled && !timer.Enabled && seek.Maximum==7 && seek.Value==0,"no motion on open");
      seek.Value=7;
      Need(Field<PictureBox>(motion,"before").Image.Width==240 && Field<PictureBox>(motion,"after").Image.Width==480,"pair");
      Need(seek.AccessibleDescription.Contains("8 of 8"),"step description");
      play.PerformClick();Need(timer.Enabled && seek.Value==0,"restart");
      seek.Focus();
      Need(PadKey(motion,2) && seek.Value==1 && !timer.Enabled,"controller steps and pauses");
      play.PerformClick();play.PerformClick();Need(!timer.Enabled,"pause");
      motion.Close();
   }
   using(var cover=Window("CoverWindow")){
      Inspect(cover);
      Field<TextBox>(cover,"title").Text="The Coastal Journey";
      Field<TextBox>(cover,"subtitle").Text="Sub-series 02";
      var style=Field<ComboBox>(cover,"style");
      var shape=Field<ComboBox>(cover,"shape");
      var picture=Field<PictureBox>(cover,"preview");
      var saveCover=Field<Button>(cover,"save");
      for(int c=0;c<3;c++)for(int aspect=0;aspect<2;aspect++){
        style.SelectedIndex=c;shape.SelectedIndex=aspect;
        Need(!saveCover.Enabled && picture.Image==null,"discard old cover");
        Field<Button>(cover,"create").PerformClick();Application.DoEvents();
        Need(saveCover.Enabled && picture.Image.Width==(aspect==1?1600:1024) && picture.Image.Height==(aspect==1?900:1024),"cover content dimensions");
      }
      Field<TextBox>(cover,"title").Text="";
      Field<Button>(cover,"create").PerformClick();
      Need(!saveCover.Enabled && picture.Image==null,"empty cover");
      cover.Close();
   }
   using(var previewWindow=Window("PlaylistPreviewWindow","#EXTM3U\n#EXTINF:-1,Radio Türk\nhttps://radio.example/stream?key=secret-2581\n#EXTINF:-1,TV\nrtsp://fritz.box:554/?secret=2581")){
      previewWindow.Show(); Application.DoEvents();
      var previewList=Find<ListView>(previewWindow,"playlistRows");
      Need(previewList.Items.Count==1 && previewList.Items[0].Text=="Radio Türk","playlist initial");
      Find<CheckBox>(previewWindow,"playlistHome").Checked=true;
      Need(previewList.Items.Count==2,"playlist private toggle");
      Find<TextBox>(previewWindow,"playlistSearch").Text="Turkey";
      Need(previewList.Items.Count==1 && Tree(previewWindow).All(x=>!x.Text.Contains("2581")),"playlist privacy and filter");
      if(Environment.GetEnvironmentVariable("NARROW")=="yes")previewWindow.Size=new System.Drawing.Size(558,445);
      Application.DoEvents();
      Need(previewList.Height>40 && Tree(previewWindow).Where(x=>x is Button).All(x=>previewWindow.RectangleToScreen(previewWindow.ClientRectangle).Contains(x.RectangleToScreen(x.ClientRectangle))),"playlist layout");
      previewWindow.Close();
   }
   using(var toolsPanel=(Control)Activator.CreateInstance(asm.GetType("UnifiedToolsPanel",true),binding,null,new object[]{engine,new Action<string>(_=>{})},null))
   using(var hostWindow=new Form()){
      hostWindow.ClientSize=new System.Drawing.Size(820,600);
      toolsPanel.Dock=DockStyle.Fill;hostWindow.Controls.Add(toolsPanel);
      hostWindow.Show();Application.DoEvents();
      var groupList=Tree(toolsPanel).OfType<ListView>().Single();
      Need(groupList.Columns[1].Text=="Tasks" && groupList.Items.Count>=12 && !Tree(toolsPanel).Any(x=>x.Text.Contains("Still open")||x.Text.Contains("App comparison")||x.Text.Contains("Path missing")),"public tools");
      Tree(toolsPanel).OfType<TextBox>().Single().Text="M3U";Application.DoEvents();
      Need(groupList.Items.Count==1 && Tree(toolsPanel).Any(x=>x.Text.StartsWith("Opening the sender list")),"playlist navigation");
      hostWindow.Close();
   }
   using(var videoSetup=Window("VideoSetupWindow",engine,1)){
      videoSetup.Show();Application.DoEvents();
      Need(Find<CheckBox>(videoSetup,"videoChoice1").Checked && !Find<CheckBox>(videoSetup,"videoChoice0").Checked,"video selected row");
      string[] tools={"yt-dlp.exe","ffmpeg.exe","deno.exe"};
      var initialOptions=engine.GetYouTubeOptions();
      for(int ix=0;ix<3;ix++){
          var name=Path.Combine(Storage.Root,tools[ix]);
          File.WriteAllText(name,"fixture, not executable");
          Find<TextBox>(videoSetup,"videoPath"+ix).Text=name;
      }
      Find<CheckBox>(videoSetup,"videoStreams").Checked=true;
      Click(videoSetup,"videoSave");
      var stored=engine.GetYouTubeOptions();
      Need(stored.Enabled==initialOptions.Enabled && stored.MaximumHeight==initialOptions.MaximumHeight &&
          stored.Executable.EndsWith("yt-dlp.exe") && stored.FfmpegExecutable.EndsWith("ffmpeg.exe") &&
          stored.DenoExecutable.EndsWith("deno.exe") && engine.GetSettings().HlsFfmpegPath==stored.FfmpegExecutable,"video paths");
      videoSetup.Close();
      Console.WriteLine("PASS playlist, public tools and three selected helper paths");
   }
   using(var lab=Window("TextLabWindow")){
      Inspect(lab);
      var box=Field<TextBox>(lab,"input");
      box.Text="Test alpha end-of-test";box.Focus();box.Select(5,5);
      using var timerRead=new System.Windows.Forms.Timer{Interval=60};
      string shown=null;
      timerRead.Tick+=(_,_)=>{
          timerRead.Stop();
          var window=Application.OpenForms.Cast<Form>().First(w=>w.GetType().Name=="ReadingWindow");
          shown=Field<TextBox>(window,"text").Text;
          window.Close();
      };
      timerRead.Start();
      Need(Key(lab,Keys.Control|Keys.Shift|Keys.R).Handled && shown=="alpha" && box.ContainsFocus,"read selection");
      if(i==0){
        shown=null;timerRead.Start();
        Need(PadKey(lab,32768) && shown=="alpha" && box.ContainsFocus,"controller Y");
      }
      lab.Close();
   }
   using(var speech=Window("SpeechWindow","Offline-Text")){
      speech.Show();
      for(int n=0;n<500 && Field<Label>(speech,"status").Text.Contains("Loaded …");n++){Application.DoEvents();System.Threading.Thread.Sleep(10);}
      var voices=Field<ComboBox>(speech,"voices");
      Need(Field<Button>(speech,"play").Enabled==(voices.Items.Count>0) && !Field<Button>(speech,"pause").Enabled && !Field<Button>(speech,"stop").Enabled,"speech without auto start");
      Inspect(speech);
      var pace=Field<ComboBox>(speech,"speed");
      pace.Focus();Need(PadKey(speech,2) && pace.SelectedIndex==2,"speech speed via controller");
      Need(Key(speech,Keys.F6).Handled && !pace.ContainsFocus,"speech next region");
      speech.Close();
   }
   using(var r=Window("ReadingWindow","Test of the message")){
      Inspect(r);
      var region=(TextBox)r.Controls.Find("readingText",true).Single();
      Need(region.WordWrap && region.Width<=r.ClientSize.Width,"text must wrap within window");
      region.Text="Test der Meldung\r\nzweite Zeile\r\nletzte Zeile";
      region.Focus();region.Select(2,3);
      float initial=region.Font.Size;
      Need(Key(r,Keys.Control|Keys.Add).Handled && region.Font.Size>initial && region.SelectedText=="st ","zoom in");
      Need(Key(r,Keys.Control|Keys.D0).Handled && Math.Abs(region.Font.Size-initial)<.05 && region.SelectedText=="st ","zoom reset");
      using(var watchSpeech=new System.Windows.Forms.Timer{Interval=80}){
          bool selected=false;
          watchSpeech.Tick+=(_,_)=>{
              watchSpeech.Stop();
              var speech=Application.OpenForms.Cast<Form>().Single(x=>x.GetType().Name=="SpeechWindow");
              selected=Field<TextBox>(speech,"preview").Text=="st " && !Field<Button>(speech,"stop").Enabled;
              speech.Close();
          };
          watchSpeech.Start();
          ((Button)r.Controls.Find("readingSpeak",true).Single()).PerformClick();
          Need(selected && region.SelectedText=="st ","speech selection");
      }
      region.Select(0,0);
      Need(PadKey(r,2) && region.SelectionStart>0 && PadKey(r,1) && region.SelectionStart==0,"read by line");
      if(i==0)Console.WriteLine("OK zoom and selected text, controller Y and reading lines, movie steps");
      r.Close();
   }
   using(var k=Window("KeyboardWindow","all")){
    Inspect(k);var keyRows=Field<ListView>(k,"commands");
    Need(keyRows.Items.Count==KeyboardGuide.List().Length,"help count");
    Field<TextBox>(k,"filter").Text="Apple hits";
    var aliasRows=keyRows.Items.Cast<ListViewItem>().Select(row=>row.Name).Order().ToArray();
    Need(aliasRows.SequenceEqual(new[]{"details.Ctrl+G","details.Ctrl+Shift+G","lists.Ctrl+G","lists.Ctrl+Shift+G"}.Order()) && k.AcceptButton==null,"alias filter "+string.Join(",",aliasRows));
    k.Close();
   }
   using(var h=Window("NoticeWindow",engine)){
    Inspect(h);
    var list=Field<ListView>(h,"list");
    var first=list.Items[0]; first.Selected=true; first.Focused=true;
    h.GetType().GetMethod("Reload",binding).Invoke(h,null);
    Need(list.SelectedItems.Count==1 && list.SelectedItems[0].Name==first.Name && list.FocusedItem.Name==first.Name,"event identity");
    h.Close();
   }
   using(var f=Window("MediaBridgeWindow",engine)){Inspect(f);f.Close();}
   using(var m=Window("MediaMatchWindow",engine,audio)){Inspect(m);m.Close();}
   var lyricTrack=MediaTimeline.Load(words);
   using(var transcript=Window("TranscriptWindow",lyricTrack,lyricTrack,-500,0,250)){
      Inspect(transcript);
      var rows=Field<ListBox>(transcript,"lines");
      var go=Field<Button>(transcript,"jump");
      Need(rows.Items.Count==4 && go.Enabled,"transcript overlap at zero");
      rows.SelectedIndex=3;
      Need(!go.Enabled && Field<TextBox>(transcript,"reading").Text=="Second","outside clip");
      var term=Field<TextBox>(transcript,"search");
      term.Text="Second";
      Need(!go.Enabled && rows.Items.Count==0,"stale timestamps");
      Field<Button>(transcript,"find").PerformClick();
      for(int k=0;k<150 && rows.Items.Count==0;k++){Application.DoEvents();System.Threading.Thread.Sleep(10);}
      Need(rows.Items.Count==2 && !go.Enabled,"second track");
      transcript.Close();
   }
   using(var p=Window("MediaPlayerWindow",engine,audio)){
    Inspect(p);
    var sample=Field<Button>(p,"sample");sample.Select();sample.Focus();
    Need(!Key(p,Keys.Space).Handled && !Field<bool>(p,"playing"),"space stolen");
    var list=Field<ListBox>(p,"queue");list.Select();list.Focus();
    Need(Key(p,Keys.F6).Handled && !list.Focused,"keyboard group");
    Need(Math.Abs(Field<Label>(p,"primary").Font.SizeInPoints-scale/10f)<.1,"subtitle");
    list.Select();
    using(var probe=new System.Windows.Forms.Timer{Interval=120}){
       bool selected=false;
       probe.Tick+=(_,_)=>{
          probe.Stop();
          var modal=Application.OpenForms.Cast<Form>().Single(w=>w.GetType().Name=="TranscriptWindow");
          try{
            var rows=Field<ListBox>(modal,"lines");
            rows.SelectedIndex=1;
            selected=Field<TextBox>(modal,"reading").Text=="Second" && Field<Button>(modal,"jump").Enabled;
            Field<Button>(modal,"jump").PerformClick();
          }finally{if(modal.DialogResult!=DialogResult.OK)modal.Close();}
       };
       Field<NumericUpDown>(p,"offset").Value=100;
       probe.Start();
       Need(Key(p,Keys.Control|Keys.F).Handled && selected,"keyboard transcript");
       Need(Field<int>(p,"position")==1100 && Field<Label>(p,"primary").Text=="Second" && !Field<bool>(p,"playing"),"seek stays paused");
       if(i==0)Console.WriteLine("OK Ctrl+F timed lyrics at 1100 ms, overlap, clipped range, no playback");
    }
    list.Select();
    Need(Key(p,Keys.Control|Keys.M).Handled && p.TopMost,"mini keyboard");
    Application.DoEvents();
    var playButton=Field<Button>(p,"play");
    playButton.Select();
    playButton.Focus();Application.DoEvents();
    Need(!list.Visible && playButton.Visible && playButton.ContainsFocus,"mini controls focus "+playButton.CanFocus+" "+playButton.ContainsFocus+" "+playButton.IsHandleCreated+" "+playButton.Bounds+" "+p.ActiveControl?.Name+" "+Field<Label>(p,"status").Text);
    Need(Key(p,Keys.Escape).Handled && !p.TopMost && list.Visible && !p.IsDisposed,"return to full player");
    p.Close();
   }
   Console.WriteLine("OK "+scale+"% accessibility, controls="+controls+" F6/Shift+F6 Tab/Shift+Tab, no unrequested playback");
 }

 foreach(var sample in new[]{keepBoth,discard,overwrite}){
    using var w=Window("DestinationConflictWindow",engine,sample.Id);
    w.Show();Application.DoEvents();
    var old=Path.Combine(Storage.Root,sample.Id+"-original.bin");
    Need(Find<Button>(w,"conflictLater").Focused && File.ReadAllText(old)=="old","defer default");
    Click(w,sample.Id=="rename"?"conflictKeep":sample.Id=="skip"?"conflictSkip":"conflictReplace");
    if(sample.Id!="rename"){
        Need(File.ReadAllText(old)=="old" && engine.TaskDetails(sample.Id).PendingOutputName!=null,"early commit");
        Click(w,"conflictConfirm");
    }
    var result=engine.TaskDetails(sample.Id);
    Need(result.PendingOutputName==null && File.ReadAllText(old)==(sample.Id=="replace"?"new":"old"),"destination "+sample.Id);
    if(sample.Id=="skip")Need(result.Task.Status=="skipped" && result.Output==null,"skip output");
    else Need(result.Output!=null && File.ReadAllText(result.Output)=="new" && (sample.Id!="rename" || old!=result.Output),"retained outputs");
    w.Close();
 }
 Console.WriteLine("OK defer, both, skip, replace with real synthetic bytes");
 Console.WriteLine($"OK {cycles} complete Tab paths, read status and return to focus");
 var stat=BindingFlags.NonPublic|BindingFlags.Static;
 var cmd=asm.GetType("KeyboardCommands");
 var parse=cmd.GetMethod("Parse",stat);
 var resolve=cmd.GetMethod("Resolve",stat);
 var allKeys=KeyboardGuide.List();
 foreach(var item in allKeys){
  var key=(Keys)parse.Invoke(null,new object[]{item.Code});
  if(!item.Native)Need((string)resolve.Invoke(null,new object[]{item.Area,key,false})==item.Id,"mapping "+item.Id);
 }
 Need(resolve.Invoke(null,new object[]{"main",Keys.Control|Keys.Alt|Keys.N,false})==null,"AltGr");
 Need(resolve.Invoke(null,new object[]{"main",Keys.Control|Keys.N,true})==null,"typing");
 var pad=asm.GetType("ControllerNavigation");
 var edge=pad.GetMethod("Edge",stat);
 object[] state=new object[]{(ushort)65535,(ushort)4096};
 bool Button(int v){state[1]=(ushort)v;return edge.Invoke(null,state)!=null;}
 Need(!Button(4096) && !Button(0) && Button(4096) && !Button(4096) && !Button(8192) && !Button(0) && !Button(4097),"held or reconnected");
 using(var q=Window("ActionSearchWindow",engine)){
    q.Show();Application.DoEvents();
    bool Press(int v)=>(bool)pad.GetMethod("Dispatch",stat).Invoke(null,new object[]{q,(ushort)v});
    Need(Press(8) && Field<ListBox>(q,"entries").ContainsFocus,"pad focus");
    Need(Press(2) && Field<ListBox>(q,"entries").SelectedIndex==1,"pad scroll");
    Need(Press(8192) && q.DialogResult==DialogResult.Cancel,"pad cancel");
 }
 Console.WriteLine("OK "+allKeys.Length+" accelerator entries, exact modifiers, simulated controller and cancellation");
 using(var main=Window("MainWindow",engine)){
    main.Show();Application.DoEvents();MapTargets(main);
    var search=Field<TextBox>(main,"taskSearch");
    var jobs=Field<ListView>(main,"jobs");
    main.WindowState=FormWindowState.Normal;
    main.ClientSize=new System.Drawing.Size(935,630);Application.DoEvents();
    var rail=Tree(main).Single(c=>c.Name=="navigation");
    var navButton=Tree(main).OfType<Button>().Single(c=>c.Name=="navigationMode");
    var firstNav=rail.Controls[0];
    Need(firstNav.Width<90 && firstNav.Height>=44 && !string.IsNullOrEmpty(firstNav.AccessibleName),"compact and touch");
    navButton.PerformClick();Application.DoEvents();
    Need(firstNav.Width>=170 && firstNav.Height>=44,"show navigation text");
    navButton.PerformClick();Application.DoEvents();
    Need(firstNav.Width<90,"hide navigation text");
    // The navigation switches at 1100 logical pixels. With 120 DPI, 1280
    // physical pixels are still compact. Use a wide logical size on both displays.
    main.ClientSize=new System.Drawing.Size(Math.Max(1280,main.LogicalToDeviceUnits(1160)),700);Application.DoEvents();
    Need(firstNav.Width>=170 && firstNav.Height>=44,"expanded navigation");
    jobs.Select();Application.DoEvents();
    Need(Key(main,Keys.Control|Keys.F).Handled && search.ContainsFocus,"main Ctrl F");
    search.Text="nothing";Need(Key(main,Keys.Escape).Handled && search.Text=="","filter Escape");
    Need(!Key(main,Keys.Control|Keys.C).Handled && !Key(main,Keys.Control|Keys.V).Handled,"editing");
    Need(Key(main,Keys.F6).Handled && !search.ContainsFocus,"main F6");
    Need(!Field<System.Windows.Forms.Timer>(main,"timer").Enabled,"offline timer");
    var originalPolicy=AiPreferences.Load();
    try{
        using var group=new FlowLayoutPanel();
        main.GetType().GetMethod("AddAiSettings",binding).Invoke(main,new object[]{group});
        var cloud=(CheckBox)group.Controls.Find("disableOnlineAi",true).Single();
        var local=(CheckBox)group.Controls.Find("disableLocalAi",true).Single();
        cloud.Checked=true;
        local.Checked=true;
        Need(AiPreferences.Load()==new AiPreferences(true,true),"disable AI");
        using(var readOff=Window("ReadingWindow","Offline")){
            Need(!readOff.Controls.Find("readingSpeak",true).Single().Enabled,"voice policy");
        }
        using(var blocked=Window("ActionSearchWindow",engine)){
            blocked.Show();Application.DoEvents();
            Need(!blocked.Controls.Find("actionSuggest",true).Single().Enabled && Field<ListBox>(blocked,"entries").Items.Count>0,"search without AI");
            Find<TextBox>(blocked,"actionSearch").Text="Hidden hooks";
            using var watchSteps=new System.Windows.Forms.Timer{Interval=80};
            bool stepsSeen=false;
            watchSteps.Tick+=(_,_)=>{
                var reader=Application.OpenForms.Cast<Form>().FirstOrDefault(f=>f.GetType().Name=="ReadingWindow");
                if(reader==null)return;
                watchSteps.Stop();
                stepsSeen=Find<TextBox>(reader,"readingText").Text.Contains("Ctrl+ blank") &&
                         !Find<Button>(reader,"readingSpeak").Enabled;
                reader.Close();
            };
            watchSteps.Start();
            Click(blocked,"actionSteps");
            Need(stepsSeen && blocked.DialogResult==DialogResult.None && Find<Button>(blocked,"actionSteps").Focused,"AI-free steps without action");
            Console.WriteLine("OK action reading with AI disabled, focus restored, no action");
            blocked.Close();
        }
        using(var a=Window("WindowsAiWindow")){
            a.Show();Application.DoEvents();
            Need(!Field<Button>(a,"demo").Enabled && Field<TextBox>(a,"example").Text.Length>0,"examples read-only");
            var catalog=Field<ListBox>(a,"list");
            foreach(var f in catalog.Items.Cast<AiFeature>().Where(f=>f.Id is "phi-silica" or "onnx-genai").ToArray()){
                catalog.SelectedItem=f;
                Need(!Field<Button>(a,"demo").Enabled && Field<Label>(a,"description").Text.Contains("Local AI is turned off"),"local capability policy");
            }
            a.Close();
        }
        cloud.Checked=false;
        Need(AiPreferences.Load()==new AiPreferences(false,true),"independent cloud option");
        cloud.Checked=true;
        local.Checked=false;
        Need(AiPreferences.Load()==new AiPreferences(true,false),"local only");
        Console.WriteLine("OK AI privacy controls, save and re-read, plain search stays available");
    }finally{originalPolicy.Save();}
    main.Close();
 }
 Console.WriteLine("OK UI map "+targetMap.Length+" windows "+targetMap.Sum(m=>m.Targets.Length)+" target IDs and control types");
 Console.WriteLine("OK guarded main window, adaptive navigation, touch size, F6, filter, escape and editor precedence");

 using(var codeView=Window("VisionWindow",new object[]{null,0})){
    codeView.GetType().GetMethod("Example",binding).Invoke(codeView,new object[]{"ocr"});
    codeView.Show();Application.DoEvents();
    var pick=Field<Button>(codeView,"identifier");
    var output=Field<TextBox>(codeView,"words");
    using var select=new System.Windows.Forms.Timer{Interval=80};
    bool crop=false;
    select.Tick+=(_,_)=>{
        var box=Application.OpenForms.Cast<Form>().FirstOrDefault(x=>x.GetType().Name=="PictureAreaWindow");
        if(box==null)return;
        select.Stop();
        crop=!Field<ComboBox>(box,"effect").Visible;
        ((Button)box.Controls.Find("areaApply",true).Single()).PerformClick();
    };
    select.Start();pick.PerformClick();
    for(int n=0;n<600 && !pick.Enabled;n++){Application.DoEvents();System.Threading.Thread.Sleep(10);}
    Need(crop && output.Text=="MT-2048" && Field<Button>(codeView,"analyze").Enabled,"code demo "+output.Text+" "+Field<Label>(codeView,"status").Text);
    Console.WriteLine("OK identifier from selected example pixels, no language pack");
    codeView.Close();
 }
 var readCode=asm.GetType("PrintedIdentifier").GetMethod("Read",stat);
 var toFrame=asm.GetType("VisionWindow").GetMethod("FromBitmap",stat);
 string ReadCode(VisionFrame frame)=> (string)readCode.Invoke(null,new object[]{frame,System.Threading.CancellationToken.None});
 using(var card=new System.Drawing.Bitmap(490,100,System.Drawing.Imaging.PixelFormat.Format32bppArgb)){
    foreach(var row in new[]{"PX-5927","AB-6348","20261216","1234567890"}){
        using(var graphic=System.Drawing.Graphics.FromImage(card)){
            using var font=new System.Drawing.Font(row.StartsWith("PX")?"Consolas":"Segoe UI",row.Length==8?32:46,System.Drawing.FontStyle.Regular,System.Drawing.GraphicsUnit.Pixel);
            graphic.Clear(System.Drawing.Color.White);
            graphic.DrawString(row,font,System.Drawing.Brushes.Black,20,15);
        }
        var frame=(VisionFrame)toFrame.Invoke(null,new object[]{card});
        string decoded=ReadCode(frame);
        Console.WriteLine("code synthetic "+row+" -> "+decoded);
        Need(decoded==row,"wrong code");
    }
 }
 var blank=new VisionFrame(90,35,new byte[90*35*4]);
 try{ReadCode(blank);throw new Exception("blank image");}catch(TargetInvocationException e)when(e.InnerException is FormatException){}
 var keepPolicy=AiPreferences.Load();
 try{
    new AiPreferences(true,true).Save();
    try{ReadCode(blank);throw new Exception("disabled");}catch(TargetInvocationException e)when(e.InnerException is FormatException && e.InnerException.Message.Contains("deaktiviert")){}
 }finally{keepPolicy.Save();}
 Console.WriteLine("OK blank image rejected and local policy enforced");
 string photo=Path.Combine(Storage.Root,"synthetic.png");
 using(var pixels=new System.Drawing.Bitmap(60,30))
 {
    using(var g=System.Drawing.Graphics.FromImage(pixels)){
       g.Clear(System.Drawing.Color.Navy);
       g.FillRectangle(System.Drawing.Brushes.White,20,4,10,10);
    }
    pixels.Save(photo,System.Drawing.Imaging.ImageFormat.Png);
 }
 using(var v=Window("VisionWindow",new object[]{null,0})){
    Inspect(v);
    Need(!Tree(v).Single(c=>c.Name=="clickToDo").Enabled,"OS capture action locked");
    void Pump(){
      for(int n=0;n<500 && Field<Button>(v,"stop").Enabled;n++){Application.DoEvents();System.Threading.Thread.Sleep(10);}
      Application.DoEvents();
    }
    var task=(System.Threading.Tasks.Task)v.GetType().GetMethod("SelectFile",binding).Invoke(v,new object[]{photo});
    Pump();Need(task.IsCompleted && Field<Button>(v,"enhance").Enabled,"image load");
    var shield=(CheckBox)v.Controls.Find("visionPrivacy",true).Single();
    shield.Checked=true;
    Need(!v.Controls.Find("clickToDo",true).Single().Enabled,"capture request while shielded");
    using(var observer=new System.Windows.Forms.Timer{Interval=60}){
        bool colours=false;
        observer.Tick+=(_,_)=>{
            var window=Application.OpenForms.Cast<Form>().FirstOrDefault(w=>w.GetType().Name=="ReadingWindow");
            if(window==null)return;
            observer.Stop();
            colours=Field<TextBox>(window,"text").Text.Contains("Bottom right · Blue");
            if(shield.Checked){
                object[] parameters={window.Handle,(uint)0};
                bool queried=(bool)asm.GetType("WindowsImageOptions").GetMethod("GetWindowDisplayAffinity",stat).Invoke(null,parameters);
                colours=colours && queried && (uint)parameters[1]==17;
                Console.WriteLine("OK verified protected child reader using per-window flag="+parameters[1]);
            }else Console.WriteLine("NO per-window capture protection available in guest");
            window.Close();
        };
        observer.Start();
        Field<Button>(v,"colours").PerformClick();Pump();
        Need(colours,"colour reading by region");
    }
    shield.Checked=false;
    Field<Button>(v,"cutout").PerformClick();Pump();
    var mask=(System.Drawing.Bitmap)Field<PictureBox>(v,"right").Image;
    Need(mask!=null && mask.GetPixel(0,0).A==0 && mask.GetPixel(24,8).A==255,"background");
    Field<Button>(v,"enhance").PerformClick();Pump();
    var resized=Field<PictureBox>(v,"right").Image;
    Need(resized!=null && resized.Width==120 && resized.Height==60,"image preview "+Field<Label>(v,"status").Text);
    var saveImage=v.GetType().GetMethod("WriteCopy",stat);
    string copy=Path.Combine(Storage.Root,"copy-"+Guid.NewGuid().ToString("N")+".png");
    saveImage.Invoke(null,new object[]{resized,copy});
    try{saveImage.Invoke(null,new object[]{resized,photo});throw new Exception("overwrote");}
    catch(TargetInvocationException x) when(x.InnerException is IOException){}
    using(var b=new System.Drawing.Bitmap(photo))Need(b.Width==60,"original");
    using(var b=new System.Drawing.Bitmap(copy))Need(b.Width==120,"export");
    v.Close();
 }
 Console.WriteLine("OK local image preview, 2x PNG export and original protected");
 Console.WriteLine("desktop="+Convert.ToHexString(SHA256.HashData(File.ReadAllBytes("MultiTunnelDL.dll"))));
 }finally{engine.DisposeAsync().AsTask().GetAwaiter().GetResult();}

 typeof(OfflineTestGuard).GetMethod("Verify",BindingFlags.NonPublic|BindingFlags.Static).Invoke(null,null);
 Console.WriteLine("OK offline guard");
 return 0;
 } catch(Exception ex){Console.WriteLine(ex.ToString());return 1;}
}
}