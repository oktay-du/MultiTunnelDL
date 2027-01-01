// Real Windows.Media.Ocr through the packaged native bridge. Only rendered fixtures in an isolated guest.
using System;
using System.Windows.Forms;
using System.Drawing;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Linq;
using System.Reflection;
using MultiTunnelDL.Core;

internal static class OcrChecks
{
    const BindingFlags Bind=BindingFlags.NonPublic|BindingFlags.Public|BindingFlags.Instance;
    static void Need(bool value,string why){if(!value)throw new Exception(why);}
    static void Pump(Func<bool> ready){
        long max=Environment.TickCount64+18000;
        do{Application.DoEvents();Thread.Sleep(15);}while(!ready() && Environment.TickCount64<max);
        Need(ready(),"processing deadline");
    }
    static T Run<T>(Func<T> read)=>Task.Run(read).GetAwaiter().GetResult();
    static readonly string[] Sample={"Package number 2048","Check size 72 MB"};
    static VisionFrame Frame(Type window,bool dark=false,bool blank=false)
    {
        using var picture=new Bitmap(800,205,PixelFormat.Format32bppArgb);
        using var g=Graphics.FromImage(picture);
        using var text=new Font("Segoe UI",49,FontStyle.Regular,GraphicsUnit.Pixel);
        g.TextRenderingHint=TextRenderingHint.AntiAliasGridFit;
        g.Clear(dark?Color.Black:Color.White);
        if(!blank)for(int i=0;i<Sample.Length;i++)g.DrawString(Sample[i],text,dark?Brushes.White:Brushes.Black,35,24+80*i);
        g.Flush();
        return (VisionFrame)window.GetMethod("FromBitmap",BindingFlags.NonPublic|BindingFlags.Static).Invoke(null,[picture]);
    }
    static void CheckText(string value,string name){
        string[] lines=value.Split(new[]{"\r\n","\n"},StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries);
        Console.WriteLine(name+" = "+string.Join(" / ",lines));
        Need(lines.SequenceEqual(Sample),name+" content");
    }
    static void Blocked(Action test){
        try{test();throw new Exception("local AI denial missing");}catch(FormatException e){Need(e.Message.Contains("deaktiviert"),"AI policy");}
    }
    [STAThread]
    static int Main(){
        try{
            Need(Environment.UserName=="WDAGUtilityAccount" && Environment.GetEnvironmentVariable("MTDL_UIA_ISOLATED")=="1" &&
                Environment.CurrentDirectory.Equals(@"C:\mt\dist\Windows",StringComparison.OrdinalIgnoreCase) &&
                Environment.GetEnvironmentVariable("MULTITUNNELDL_DATA")==@"C:\mt\UiData","sandbox");
            Console.OutputEncoding=new System.Text.UTF8Encoding(false);
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
            Control.CheckForIllegalCrossThreadCalls=true;
            OfflineTestGuard.Seal();
            using var owner=Storage.TryOwn();
            LocalUsers.InitializeStandard();
            var window=Assembly.LoadFrom("MultiTunnelDL.dll").GetType("VisionWindow",true);
            var sample=Frame(window);
            var initial=(byte[])sample.Bgra.Clone();
            new AiPreferences(true,true).Save();
            Blocked(()=>Run(LocalVision.InstalledLanguages));
            Blocked(()=>Run(()=>LocalVision.Recognize(sample)));
            new AiPreferences(true,false).Save();
            var tags=Run(LocalVision.InstalledLanguages);
            Console.WriteLine("OCR languages="+string.Join(", ",tags)+" onlineDisabled="+AiPreferences.Load().OnlineDisabled);
            if(tags.Length==0){
                try{Run(()=>LocalVision.Recognize(sample));throw new Exception("missing error");}
                catch(NotSupportedException e){Need(e.Message.Contains("ID"),"no fallback message");}
                Need(Environment.GetEnvironmentVariable("MTDL_NO_OCR_EXPECTED")=="1","no installed German fixture");
                Console.WriteLine("OK no language, understandable fallback, no recognition claimed");
            }else{
                string tag=tags.Single(x=>x.Equals("de-DE",StringComparison.OrdinalIgnoreCase));
                CheckText(Run(()=>LocalVision.Recognize(sample)),"auto");
                var gray=new byte[540*76];
                for(int y=0;y<76;y++)for(int x=0;x<540;x++)gray[y*540+x]=sample.Bgra[((y+14)*800+x)*4];
                var query=new OcrFindRequest(540,76,gray,"Number","DE-de");
                var hit=OcrSearch.Find(query,default).GetAwaiter().GetResult();
                Need(hit.MatchingLines is [1] && hit.Language=="de-DE","OCR match");
                Need(OcrSearch.Find(query with {Query="included?"},default).GetAwaiter().GetResult().MatchingLines.Length==0,"OCR false hit");
                System.IO.File.WriteAllText("ocr-sample.json",System.Text.Json.JsonSerializer.Serialize(query,Storage.Json));
                Console.WriteLine("OK OCR query and absent term in first line of synthetic fixture");
                CheckText(Run(()=>LocalVision.Recognize(sample,tag)),"de");
                CheckText(Run(()=>LocalVision.Recognize(Frame(window,true),tag)),"dark");
                Need(string.IsNullOrEmpty(Run(()=>LocalVision.Recognize(Frame(window,blank:true),tag))),"blank");
                try{Run(()=>LocalVision.Recognize(sample,"xx-ZZ"));throw new Exception("wrong language accepted");}
                catch(NotSupportedException){Console.WriteLine("OK unknown language rejected");}
                Need(sample.Bgra.SequenceEqual(initial),"changed original");
            }
            // Use the real WinForms dispatcher so modal area pickers restore the
            // same synchronization context that handles the native OCR continuation.
            using var context=new ApplicationContext();
            Exception uiFailure=null;
            void Start(object sender,EventArgs args){
                Application.Idle-=Start;
                try{Exercise();}catch(Exception ex){uiFailure=ex;}
                finally{context.ExitThread();}
            }
            Application.Idle+=Start;
            Application.Run(context);
            if(uiFailure!=null)throw new Exception("dialog",uiFailure);
            void Exercise(){
                using var f=(Form)Activator.CreateInstance(window,Bind,null,[null,0],null);
                T ControlOf<T>(string id)where T:Control=>(T)f.Controls.Find(id,true).Single();
                var status=ControlOf<Label>("visionStatus");
                var choices=ControlOf<ComboBox>("visionLanguage");
                var output=ControlOf<TextBox>("visionOutput");
                var analyze=ControlOf<Button>("visionAnalyze");
                bool Done()=>window.GetField("active",Bind).GetValue(f)==null;
                void Click(string id){
                    var button=ControlOf<Button>(id);Need(button.Enabled && button.Visible,id);
                    button.PerformClick();Pump(Done);
                }
                window.GetMethod("Example",Bind).Invoke(f,["ocr"]);
                f.Show();Application.DoEvents();
                Need(output.TextLength==0 && !analyze.Enabled && choices.Items.Count==1,"OCR started on open");
                Click("visionLanguages");
                Need(choices.Items.Count==tags.Length+1,"chooser");
                if(tags.Length>0){
                    choices.SelectedIndex=1;
                    Click("visionLanguages");Need(choices.SelectedIndex==1,"lost language");
                    Click("visionOcr");
                    Console.WriteLine("example="+output.Text.Replace("\r\n"," / "));
                    Need(output.Text.Contains("2048") && analyze.Enabled,"example digits");
                    window.GetField("source",Bind).SetValue(f,sample);
                    var ocr=ControlOf<Button>("visionOcr");
                    Need(ocr.Focus(),"OCR button");
                    Click("visionOcr");CheckText(output.Text,"UI");
                    Need(output.ContainsFocus && output.SelectionStart==0 && output.SelectionLength==0,"OCR text focus");
                    Need(ocr.Focus(),"OCR button again");
                    ocr.PerformClick();
                    Need(ControlOf<Button>("visionCancel").ContainsFocus,"cancel focus");
                    var privacy=ControlOf<CheckBox>("visionPrivacy");
                    Need(privacy.Focus(),"user focus choice");
                    Pump(Done);
                    Need(privacy.ContainsFocus,"user focus changed");
                    Console.WriteLine("OK focus on Cancel, result at start, deliberate move to privacy preserved");
                    Need(analyze.Enabled && output.ReadOnly && status.Text.Contains("Windows"),"missing result");
                    void Area(bool commit){
                        using var select=new System.Windows.Forms.Timer{Interval=60};
                        bool seen=false;
                        select.Tick+=(_,_)=>{
                            var picker=Application.OpenForms.Cast<Form>().FirstOrDefault(w=>w.GetType().Name=="PictureAreaWindow");
                            if(picker==null)return;
                            select.Stop();seen=true;
                            Need(!picker.Controls.Find("areaTolerance",true).Single().Visible &&
                                 !picker.Controls.Find("areaMode",true).Single().Visible,"editing in OCR selection");
                            var height=(NumericUpDown)picker.Controls.Find("areaHeight",true).Single();
                            height.Value=98;
                            var button=(Button)picker.Controls.Find(commit?"areaApply":"areaCancel",true).Single();
                            Need(!commit || button.Text.Contains("Text in the field"),"wrong command");
                            button.PerformClick();
                        };
                        Need(ControlOf<Button>("visionOcrArea").Focus(),"picker focus");select.Start();Click("visionOcrArea");
                        Need(seen,"no OCR picker");
                        Need(commit?output.Focused:ControlOf<Button>("visionOcrArea").Focused,"picker focus return "+commit);
                    }
                    string both=output.Text;
                    Area(false);Need(output.Text==both && analyze.Enabled,"dismissed crop lost text");
                    Area(true);Need(output.Text==Sample[0] && analyze.Enabled && status.Text.Contains("Section"),"wrong region "+output.Text+" status="+status.Text+" enabled="+analyze.Enabled);
                    Need(sample.Bgra.SequenceEqual(initial),"cropping mutated input");
                    Console.WriteLine("OK OCR region only first line, dismissal preserves text and source");
                    window.GetField("source",Bind).SetValue(f,Frame(window,blank:true));
                    Click("visionOcr");
                    Need(output.TextLength==0 && !analyze.Enabled && status.Text.Contains("No text"),"stale after blank");
                    window.GetField("source",Bind).SetValue(f,sample);
                    ControlOf<Button>("visionOcr").PerformClick();
                    var stop=ControlOf<Button>("visionCancel");
                    Need(stop.Enabled,"no cancel");stop.PerformClick();Pump(Done);
                    Need(output.TextLength==0 && !analyze.Enabled && status.Text.Contains("abgebrochen"),"cancelled result");
                    ControlOf<Button>("visionOcr").PerformClick();
                    new AiPreferences(true,true).Save();Pump(Done);
                    Need(output.TextLength==0 && !analyze.Enabled && !choices.Enabled && !ControlOf<Button>("visionOcr").Enabled && !ControlOf<Button>("visionOcrArea").Enabled,"AI revoked");
                    Console.WriteLine("OK UI, chooser, blank, cancellation and local revocation");
                }else{
                    Need(status.Text.Contains("ID"),"UI missing language");
                    Click("visionOcr");
                    Need(status.Text.Contains("ID") && !analyze.Enabled && output.TextLength==0,"UI no OCR");
                }
                f.Close();
            }
            new AiPreferences(true,true).Save();
            OfflineTestGuard.Verify();
            Console.WriteLine("OK OCR guest, offline guard");
            return 0;
        }catch(Exception e){Console.WriteLine(e);return 1;}
    }
}