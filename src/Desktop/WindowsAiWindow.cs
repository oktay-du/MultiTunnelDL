using System.Runtime.InteropServices;
using MultiTunnelDL.Core;

internal sealed class WindowsAiWindow : Form
{
    private readonly ListBox list=new(){Dock=DockStyle.Fill,IntegralHeight=false,HorizontalScrollbar=true,TabIndex=0};
    private readonly Label description=new(){AutoSize=true,MaximumSize=new Size(680,0),UseMnemonic=false};
    private readonly TextBox example=new(){Dock=DockStyle.Fill,TabIndex=1,ReadOnly=true,Multiline=true,
        WordWrap=true,ScrollBars=ScrollBars.Vertical,MinimumSize=new Size(0,82)};
    private readonly Button demo=new(){AutoSize=true,Text=I18n.Get("&Example Opening", "5fae1bf519be"),TabIndex=0};
    private CancellationTokenSource? checking;
    private int selectionVersion;
    internal WindowsAiWindow()
    {
        ServicesWindow.Style(this,I18n.Get("AI functions and examples", "0b483d5e93e5"),new Size(760,635));
        MinimumSize=new Size(415,340);
        FormBorderStyle=FormBorderStyle.Sizable;
        var root=new TableLayoutPanel{ColumnCount=1,RowCount=6,Dock=DockStyle.Fill,Padding=new Padding(16)};
        for(int i=0;i<6;i++)root.RowStyles.Add(new RowStyle(i==1?SizeType.Percent:SizeType.AutoSize,100));
        Controls.Add(root);
        var prefs=AiPreferences.Load();
        root.Controls.Add(new Label{Text=$"Online-KI {(prefs.OnlineDisabled?"gesperrt":"erlaubt")} {I18n.Get("· Local AI", "160f11e8ebd1")} {(prefs.LocalDisabled?"gesperrt":"erlaubt")}\r\nSettings → General → AI and privacy. The list describes the functionality. The device is not checked when opened.",AutoSize=true,MaximumSize=new Size(675,0)},0,0);
        DesktopAccess.Identify(list,"aiFeatures",I18n.Get("Functions and implementation status", "0124d626b890"));
        root.Controls.Add(list,0,1);
        DesktopAccess.Status(description,"aiDetail",I18n.Get("Conditions", "7f746fc44757"));
        root.Controls.Add(description,0,2);
        root.Controls.Add(new Label{Text=I18n.Get("Example of application", "dce78d32b523"),AutoSize=true,Padding=new Padding(0,7,0,0)},0,3);
        DesktopAccess.Identify(example,"aiExample",I18n.Get("Example of application", "dce78d32b523"));
        root.Controls.Add(example,0,4);
        var bar=new FlowLayoutPanel{Dock=DockStyle.Fill,AutoSize=true,TabIndex=2};
        var close=new Button{AutoSize=true,Text=I18n.Get("Close", "b808f6e97075"),DialogResult=DialogResult.Cancel,TabIndex=1};
        DesktopAccess.Identify(demo,"aiTry",I18n.Get("Opening Example", "a7826dd68f97"));
        var compare=new Button{AutoSize=true,TabIndex=1,Text=I18n.Get("Compare the data paths …", "e6d886031f82"),Enabled=!prefs.LocalDisabled};
        DesktopAccess.Identify(compare,"aiCompute",I18n.Get("Compare computational pathways", "870fad472612"));
        compare.Click+=async(_,_)=>{
            using var window=new ComputeWindow();
            await SettingsNavigator.Edit(this,window);
            compare.Focus();
        };
        close.TabIndex=2;
        var verify=new Button{AutoSize=true,Text=I18n.Get("&Examine models", "ed670edc5752"),Enabled=!prefs.LocalDisabled,TabIndex=2};
        DesktopAccess.Identify(verify,"aiVerifyModels",I18n.Get("Testing models", "1014ca7c9c1f"));
        verify.AccessibleDescription=I18n.Get("Checks signatures and all existing files, also checks the Windows model status, no installation, no text transfer.", "2a9711ae0f3a");
        close.TabIndex=3;
        verify.Click+=async (_,_)=>{
            if(checking!=null){checking.Cancel();return;}
            int requested=selectionVersion;
            using var task=checking=new CancellationTokenSource();
            verify.Text=I18n.Get("Test to be terminated", "bcf78512bf76");verify.AccessibleName=verify.Text;
            description.Text=I18n.Get("Local image model and Phi-3 package are checked …", "358c4ce79b4a");
            try{
                var checks=await SignedPhi3.Check(task.Token);
                if(IsDisposed || Disposing || requested!=selectionVersion)return;
                task.Token.ThrowIfCancellationRequested();
                var text=checks[1].State switch {
                    "verified"=>I18n.Get("Phi-3 · Signature and all 23 files confirmed. For a local shortcut in the text window, select \"Phi-3 · local\".", "c5537cead2e5"),
                    "missing"=>I18n.Get("Phi-3 · local additional package is missing.", "c2fe10074128"),
                    _=>I18n.Get("Phi-3 · Package incomplete or modified. Model start locked.", "b716437ce91e")
                };
                if(WindowsSummary.Included && !OfflineTestGuard.IsSealed){
                    var (code,access)=await WindowsSilica.DiagnosticsAsync(task.Token);
                    if(IsDisposed || Disposing || requested!=selectionVersion)return;
                    task.Token.ThrowIfCancellationRequested();
                    text+=" Windows-KI · "+WindowsSilica.PermissionDescription(access)+" · "+WindowsSilica.Describe(code);
                }
                description.Text=(checks[0].State=="verified"?(I18n.Get("Image model · Signature confirmed.", "287ba07bb863") + " "):(I18n.Get("Image model · Signature invalid.", "1c8256963e5e") + " "))+text;
            }catch(OperationCanceledException){if(!IsDisposed && !Disposing && requested==selectionVersion)description.Text=I18n.Get("Model testing discontinued.", "121ff5695ed2");}
            catch(Exception ex) when(ex is not OutOfMemoryException){
                if(!IsDisposed && !Disposing && requested==selectionVersion)description.Text=ex is FormatException ? ex.Message:I18n.Get("Model testing failed.", "4826c88823d7");
            }finally{
                checking=null;
                if(!IsDisposed){
                    verify.Text=I18n.Get("&Examine models", "ed670edc5752");verify.AccessibleName=I18n.Get("Testing models", "1014ca7c9c1f");
                    verify.Enabled=!AiPreferences.Load().LocalDisabled;
                }
            }
        };
        FormClosing+=(_,_)=>checking?.Cancel();
        var media=new Button{Text=I18n.Get("Image and language …", "051430dddb1b"),AutoSize=true,Enabled=!prefs.LocalDisabled};
        DesktopAccess.Identify(media,"aiLocalMedia",I18n.Get("Image and language on the GPU", "6f96a3897cc2"));
        media.Click+=async(_,_)=>{
            if(AiPreferences.Load().LocalDisabled)return;
            using var window=new LocalMediaWindow();
            await SettingsNavigator.Edit(this,window);
        };
        bar.Controls.AddRange([demo,media,compare,verify,close]);
        root.Controls.Add(bar,0,5);
        CancelButton=close;
        DesktopAccess.Dialog(this,root,new Size(700,600),list,example,bar);
        list.SelectedIndexChanged+=(_,_)=>Describe();
        demo.Click+=(_,_)=>OpenDemo();
        list.KeyDown+=(_,e)=>{if(e.KeyData==Keys.Enter && demo.Enabled){e.SuppressKeyPress=true;OpenDemo();}};
        list.Items.AddRange(LocalAssistance.Features().Select(feature=>
            feature.Id=="phi-silica" && !prefs.LocalDisabled && WindowsSummary.Included ? feature with{State="Helpers are available"} :
            feature.Id=="onnx-genai" && !prefs.LocalDisabled && OnnxSummary.Included
              ? feature with{State="Package present"}:feature).ToArray());
        list.SelectedIndex=0;
        Shown+=(_,_)=>list.Focus();
    }

    private void Describe()
    {
        if(list.SelectedItem is not AiFeature feature)return;
        selectionVersion++;
        checking?.Cancel();
        example.Text=feature.Example;
        example.Select(0,0);
        var disabled=AiPreferences.Load().LocalDisabled;
        bool? included=feature.Id switch{
            "phi-silica"=>WindowsSummary.Included,
            "onnx-genai"=>OnnxSummary.Included,
            _=>null
        };
        var availability=included switch{
            null=>"",
            _ when disabled=>(I18n.Get("Local AI is turned off.", "948dee5d779a") + " "),
            false=>(I18n.Get("The model module is missing from this output, and the example uses local text search.", "14a3e0b265e8") + " "),
            true=>(I18n.Get("Check model availability only when called.", "410f7ec1d37c") + " ")
        };
        description.Text=availability+feature.Detail;
        demo.AccessibleDescription=feature.Example;
        demo.Enabled=feature.Demo!="" && !disabled;
        demo.Text=demo.Enabled?I18n.Get("&Example Opening", "5fae1bf519be"):I18n.Get("Read Examples · Local AI locked", "cb590d7e2a85");
    }

    internal bool TrySelected()
    {
        if(!demo.Enabled || list.SelectedItem==null)return false;
        OpenDemo();
        return true;
    }

    private async void OpenDemo()
    {
        if(list.SelectedItem is not AiFeature feature)return;
        checking?.Cancel();
        if(AiPreferences.Load().LocalDisabled){Describe();return;}
        try{
            using Form window=MakeDemo(feature);
            await SettingsNavigator.Edit(this,window);
        }
        catch(Exception error) when(error is FormatException or NotSupportedException or InvalidDataException)
        {description.Text=I18n.Display(error.Message);}
        finally{if(!IsDisposed)demo.Focus();}
    }

    private static Form MakeDemo(AiFeature feature)
    {
        AiPreferences.RequireLocal();
        if(feature.Demo is "actions" or "find" or "summary" or "ask")return new TextLabWindow(feature.Demo,null);
        if(feature.Demo=="motion")return new MotionWindow();
        if(feature.Demo=="cover")return new CoverWindow(I18n.Get("The Coastal Journey", "79ba0a64e7f5"),I18n.Get("Audiobook · Band 02", "32972e9642b8"));
        var picture=new VisionWindow();
        picture.Example(feature.Demo);
        return picture;
    }
}

internal static class WindowsImageOptions
{
    [DllImport("user32.dll",SetLastError=true)]
    private static extern bool SetWindowDisplayAffinity(IntPtr hwnd,uint value);
    [DllImport("user32.dll",SetLastError=true)]
    private static extern bool GetWindowDisplayAffinity(IntPtr hwnd,out uint value);

    // Scope is the current image window and its lifetime. Never change any Windows privacy settings.
    internal static bool TryShield(Form window,bool hide)
    {
        if(!OperatingSystem.IsWindowsVersionAtLeast(10,0,19041)||!window.IsHandleCreated)return false;
        uint value=hide?0x11U:0U;
        return SetWindowDisplayAffinity(window.Handle,value) &&
            GetWindowDisplayAffinity(window.Handle,out uint read)&&read==value;
    }

    // Propagate an explicit opt-in to app-owned windows which can redisplay the
    // same image or text. Native file choosers are independent Windows UI.
    internal static DialogResult ShowChild(Form owner,Form child)
    {
        bool hide=false;
        for(Form? f=owner;f!=null;f=f.Owner)
            if(f is VisionWindow && f.Controls.Find("visionPrivacy",true).FirstOrDefault() is CheckBox {Checked:true}){
                hide=true;break;
            }
        if(!hide)return child.ShowDialog(owner);
        bool rejected=false;
        child.HandleCreated+=(_,_)=>{
            if(!TryShield(child,true)){
                rejected=true;
                if(child.Visible)child.Hide();
            }
        };
        child.Load+=(_,_)=>{if(rejected)child.DialogResult=DialogResult.Cancel;};
        DialogResult result=child.ShowDialog(owner);
        if(!rejected)return result;
        MessageBox.Show(owner,I18n.Get("Windows could not confirm the recording protection for the additional window.", "b076fb70aa8b"),I18n.Get("Window protection", "ac8f4f38364d"),MessageBoxButtons.OK,MessageBoxIcon.Information);
        return DialogResult.Cancel;
    }

    internal static string OfferClickToDo(Form owner)
    {
        if(AiPreferences.Load().OnlineDisabled)return I18n.Get("Online AI is deactivated.", "b24bbe736246");
        OfflineTestGuard.RequireLive("Click to Do");
        if(!OperatingSystem.IsWindowsVersionAtLeast(10,0,26100))return I18n.Get("Click to Do requires a compatible Windows PC.", "36e7599aff07");
        if(MessageBox.Show(owner,"Windows can see the contents of the entire visible screen, other open windows can be visible too.",
           "Screen for Click to Do",MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)
            return I18n.Get("Click to Do canceled.", "7bd7007c6d58");
        try
        {
            using var scheme=Microsoft.Win32.Registry.ClassesRoot.OpenSubKey("ms-clicktodo",writable:false);
            if(scheme?.GetValue("URL Protocol")==null)return I18n.Get("Click to Do is not registered on this PC.", "6c26a492ec19");
            if(AiPreferences.Load().OnlineDisabled)return I18n.Get("Online AI is deactivated.", "b24bbe736246");
            using var launched=System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("ms-clicktodo://"){UseShellExecute=true});
            return I18n.Get("Submit request to Windows.", "0bf8ffa876a3");
        }
        catch(Exception e) when(e is System.ComponentModel.Win32Exception or InvalidOperationException or UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            return I18n.Get("Windows could not start Click to Do.", "cd4649b1417a");
        }
    }
}
