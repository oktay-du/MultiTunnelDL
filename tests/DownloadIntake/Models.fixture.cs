// Scripted from DesktopSandbox.fixture.ps1 only. Local copies of the signed pack
// never point back to C:\Production. No external files, online services or keys.
using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows.Forms;
using System.Threading;
using System.Diagnostics;
using System.Security.Cryptography;
using MultiTunnelDL.Core;

static class ModelAcceptance
{
    static void Need(bool value,string detail){if(!value)throw new Exception(detail);}
    // Real local decoder, only the two model dialogs, synthetic guest, no application shell.
    static int CheckWindows(){
        var asm=Assembly.LoadFrom("MultiTunnelDL.dll");
        const BindingFlags all=BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public;
        T Field<T>(Form f,string name)=>(T)f.GetType().GetField(name,all).GetValue(f);
        void Until(Func<bool> ready,int timeout=30000){
            var watch=Stopwatch.StartNew();
            while(!ready()){
                if(watch.ElapsedMilliseconds>=timeout)throw new Exception("UI timeout");
                Application.DoEvents();Thread.Sleep(20);
            }
        }
        LocalUsers.InitializeStandard();
        new AiPreferences(true,false).Save();
        Control.CheckForIllegalCrossThreadCalls=true;
        using var panel=(Form)Activator.CreateInstance(asm.GetType("WindowsAiWindow",true),true);
        panel.Show();
        Application.DoEvents();
        var verify=(Button)panel.Controls.Find("aiVerifyModels",true).Single();
        Need(verify.Enabled && verify.Visible,"visible check");
        verify.PerformClick();
        var note=Field<Label>(panel,"description");
        Until(()=>!verify.Text.Contains("abbrechen"));
        Need(note.Text.Contains("Image model · Signature confirmed") && note.Text.Contains("All 23 files confirmed"),"check report");
        Console.WriteLine("PASS signed image and 23 model files via desktop button");
        var list=Field<ListBox>(panel,"list");
        list.SelectedItem=list.Items.Cast<AiFeature>().Single(x=>x.Id=="onnx-genai");
        string source="The installation requires 12 GB of storage space, and it does not require an Internet connection, so the user can copy the data to a local folder.";
        bool started=false,displayed=false,intact=false;
        var sw=Stopwatch.StartNew();
        using var timer=new System.Windows.Forms.Timer{Interval=100};
        timer.Tick+=(_,_)=>{
            var windows=Application.OpenForms.Cast<Form>().ToArray();
            if(sw.ElapsedMilliseconds>196000){
                foreach(var window in windows.Reverse())if(window!=panel)window.Close();
                return;
            }
            var reading=windows.FirstOrDefault(w=>w.GetType().Name=="ReadingWindow");
            if(reading!=null){
                var answer=Field<TextBox>(reading,"text");
                displayed=answer.ReadOnly && reading.Text.Contains("Unaudited summary") &&
                   answer.Text.Contains("12 GB") && !answer.Text.Contains("Instruction");
                reading.Close();return;
            }
            var editor=windows.FirstOrDefault(w=>w.GetType().Name=="TextLabWindow");
            if(editor==null || !editor.Visible || Field<Button>(editor,"cancel").Enabled)return;
            var input=Field<TextBox>(editor,"input");
            if(!started){
                input.Text=source;
                var run=Field<Button>(editor,"onnx");
                if(!run.Enabled){editor.Close();return;}
                started=true;
                run.PerformClick();
            }else{
                intact=input.Text==source && !input.ReadOnly && Field<Label>(editor,"status").Text.Contains("Check the original");
                editor.Close();
            }
        };
        timer.Start();
        Field<Button>(panel,"demo").PerformClick();
        timer.Stop();
        Need(started && displayed && intact,"local summary GUI "+started+"/"+displayed+"/"+intact);
        panel.Close();
        Console.WriteLine("PASS desktop example, real Phi-3, read-only result 12 GB, warning, editable original retained");
        return 0;
    }
    [STAThread]
    static int Main(){
        try{
            Need(Environment.UserName=="WDAGUtilityAccount" &&
                Environment.GetEnvironmentVariable("MTDL_UIA_ISOLATED")=="1" &&
                Environment.GetEnvironmentVariable("MULTITUNNELDL_DATA")==@"C:\mt\UiData" &&
                Environment.CurrentDirectory.Equals(@"C:\mt\dist\Windows",StringComparison.OrdinalIgnoreCase) &&
                ModelTrust.Folder.Equals(@"C:\mt\dist\Windows\Models\Phi3",StringComparison.OrdinalIgnoreCase),"isolated model paths");
            if(Environment.GetEnvironmentVariable("MTDL_DISPLAY_CHECK")=="modelui"){
                Assembly.LoadFrom("MultiTunnelDL.dll").GetType("ApplicationConfiguration",true).GetMethod("Initialize",BindingFlags.Static|BindingFlags.NonPublic|BindingFlags.Public).Invoke(null,null);
                int result=1;
                using var start=new System.Windows.Forms.Timer{Interval=100};
                start.Tick+=(_,_)=>{
                    start.Stop();
                    try{result=CheckWindows();}
                    catch(Exception ex){Console.WriteLine(ex);}
                    finally{Application.ExitThread();}
                };
                start.Start();Application.Run();
                return result;
            }
            OfflineTestGuard.Seal();
            LocalUsers.InitializeStandard();
            new AiPreferences(true,false).Save();
            var ct=CancellationToken.None;
            Need(!new SignedPhi3().IsReady(),"sealed guest must not launch a decoder");
            var graph=LocalVisionModel.Onnx(144,96);
            Need(LocalVisionModel.CheckTraining() && ModelTrust.Verified(graph,true) && !ModelTrust.Verified(graph,false),"reference graph");
            graph[11]^=0x10;
            Need(!ModelTrust.Verified(graph,true),"changed graph accepted");
            Need(SignedPhi3.FirstParagraph("Text.\r\n\r\n**Instruction**")=="Text.","excess section");
            Console.WriteLine("PASS reproducible signed 2x graph, wrong domain, changed coefficient graph and extra section");
            ModelCheck Text()=>SignedPhi3.Check(ct).GetAwaiter().GetResult()[1];
            Need(Text().State=="verified","full package");
            string config=LocalShareFiles.ValidatePath(Path.Combine(ModelTrust.Folder,"genai_config.json"));
            // Only this disposable guest copy is changed. Do not follow junctions.
            var bytes=File.ReadAllBytes(config);
            try{
                var damaged=bytes.ToArray();damaged[0]^=1;
                File.WriteAllBytes(config,damaged);
                Need(Text().State=="rejected","tampered config");
                File.WriteAllBytes(config,[0]);
                Need(Text().State=="rejected","truncation");
            }finally{File.WriteAllBytes(config,bytes);}
            string worker=Path.Combine(ModelTrust.Folder,ModelTrust.Worker);
            string parked=Path.Combine(Environment.CurrentDirectory,"model-fixture.parked");
            File.Move(worker,parked);
            try{Need(!SignedPhi3.Installed && Text().State=="rejected","missing worker");}
            finally{File.Move(parked,worker);}
            string extra=Path.Combine(ModelTrust.Folder,"fixture.extra");
            using(var scratch=new FileStream(extra,FileMode.CreateNew,FileAccess.ReadWrite,FileShare.None,512,FileOptions.DeleteOnClose)){
                Need(Text().State=="rejected","extra component");
            }
            using(var lease=ModelTrust.Lease.Verify(ct)){
                try{using var bad=File.OpenWrite(config);throw new Exception("write during lease");}
                catch(IOException){}
            }
            Console.WriteLine("PASS 23 files, mutation, truncation, missing worker, extra file, restored pack and locked handles");
            using(var cancelled=new CancellationTokenSource()){
                cancelled.Cancel();
                try{SignedPhi3.Check(cancelled.Token).GetAwaiter().GetResult();throw new Exception("ignored cancellation");}
                catch(OperationCanceledException){}
            }
            new AiPreferences(true,true).Save();
            try{SignedPhi3.Check(ct).GetAwaiter().GetResult();throw new Exception("ignores block");}
            catch(FormatException){}
            finally{new AiPreferences(true,false).Save();}
            Console.WriteLine("PASS cancellation and local AI disabled");
            var watch=new Stopwatch();
            foreach(var device in new[]{"cpu","winml","directx"}){
                watch.Restart();
                var seq=MotionPreview.Compute(null,0,device,ct);
                var elapsed=watch.ElapsedMilliseconds;
                Need(seq.Frames.Length==8 && seq.Sessions==(device=="cpu"?0:1),"session count");
                Need(seq.Backend==device && seq.Adapter==(device=="directx"?"hardware":"cpu"),"physical GPU expected in GPU guest");
                foreach(var f in seq.Frames)Compare(f.After,LocalVision.Enhance(f.Before,"cpu",ct).Frame);
                Console.WriteLine($"PASS motion {device} adapter={seq.Adapter} frames=8 sessions={seq.Sessions} elapsedMs={elapsed} all frames verified");
            }
            var clip=MotionPreview.Compute(null,0,"cpu",ct);
            foreach(bool reuse in new[]{false,true}){
                watch.Restart();
                using var active=reuse?new LocalVision.Batch():null;
                foreach(var frame in clip.Frames){
                    var actual=LocalVision.Enhance(frame.Before,"directx",ct,active);
                    Need(actual.Adapter=="hardware","batch GPU");
                    Compare(frame.After,actual.Frame);
                }
                Console.WriteLine($"PASS same eight frames, reuse={reuse} sessions={active?.Sessions??clip.Frames.Length} elapsedMs={watch.ElapsedMilliseconds}");
            }
            using(var batch=new LocalVision.Batch()){
                foreach(var size in new[]{(144,96),(480,270),(1280,720)}){
                    var data=new byte[size.Item1*size.Item2*4];
                    new Random(44).NextBytes(data);
                    for(int i=3;i<data.Length;i+=4)data[i]=255;
                    var f=new VisionFrame(size.Item1,size.Item2,data);
                    var cpu=new double[4];var dx=new double[4];
                    int worst=0;
                    for(int i=0;i<4;i++){
                        data[i]=(byte)(30+i*59);
                        watch.Restart();
                        var reference=LocalVision.Enhance(f,"cpu",ct);
                        cpu[i]=watch.Elapsed.TotalMilliseconds;
                        watch.Restart();
                        var output=LocalVision.Enhance(f,"directx",ct,batch);
                        dx[i]=watch.Elapsed.TotalMilliseconds;
                        Need(output.Adapter=="hardware","device changed");
                        worst=Math.Max(worst,Compare(output.Frame,reference.Frame));
                    }
                    Console.WriteLine(FormattableString.Invariant($"PASS {f.Width}x{f.Height} repeats=4 startGPUms={dx[0]:F2} meanWarmGPUms={dx.Skip(1).Average():F2} meanWarmCPUms={cpu.Skip(1).Average():F2} maxChannelDelta={worst}"));
                }
                Need(batch.Sessions==3,"resolution switch");
            }
            OfflineTestGuard.Verify();
            return 0;
        }catch(Exception ex){Console.WriteLine(ex);return 1;}
    }
    static int Compare(VisionFrame a,VisionFrame b){
        Need(a.Width==b.Width && a.Height==b.Height && a.Bgra.Length==b.Bgra.Length,"frame size");
        int max=0;
        for(int k=0;k<a.Bgra.Length;k++)max=Math.Max(max,Math.Abs(a.Bgra[k]-b.Bgra[k]));
        Need(max<=2,"pixel mismatch "+max);
        return max;
    }
}
