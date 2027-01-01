using MultiTunnelDL.Core;

internal sealed class XiaomiMirrorWindow:Form
{
    private sealed record AdapterChoice(LocalLinkAdapter Value)
    {public override string ToString()=>Value.Name+" · "+Value.Address;}
    private readonly Engine engine;
    private readonly ComboBox adapter=new(){Width=280,DropDownStyle=ComboBoxStyle.DropDownList,AccessibleName="Xiaomi-Bildschirmadapter"};
    private readonly TextBox peer=new(){Width=150,PlaceholderText=I18n.Get("Telephone IP", "f5e7dd567af2"),AccessibleName=I18n.Get("Xiaomi phone address", "f9bf4b9a6ac3")};
    private readonly NumericUpDown port=new(){Minimum=0,Maximum=65535,Width=85,AccessibleName=I18n.Get("Announced Lyra port", "f8ea9b24c465")};
    private readonly TextBox device=new(){Width=150,PlaceholderText=I18n.Get("Device ID (optional)", "c9aeadb89342"),MaxLength=8,AccessibleName=I18n.Get("Xiaomi device identifier", "d9044ef0ae3c")};
    private readonly TextBox name=new(){Width=160,Text="MultiTunnelDL",MaxLength=60,AccessibleName=I18n.Get("Own device name", "dac1716101db")};
    private readonly ComboBox height=new(){Width=120,DropDownStyle=ComboBoxStyle.DropDownList,AccessibleName=I18n.Get("Transmission quality", "f4f82d0ea302")};
    private readonly TextBox package=new(){Dock=DockStyle.Fill,PlaceholderText="z. B. com.example.app",AccessibleName=I18n.Get("Android app package identifier", "340516d2e7fb")};
    private readonly CheckBox onlyApp=new(){Text=I18n.Get("Opening a single app", "bf1cd71ef716"),AutoSize=true};
    private readonly CheckBox phoneIme=new(){Text=I18n.Get("Prefer keyboard of the phone", "4dd4dcc18182"),AutoSize=true};
    private readonly CheckBox input=new(){Text=I18n.Get("Allow mouse, touch and keyboard control", "d55a9a5206f3"),AutoSize=true};
    private readonly CheckBox record=new(){Text=I18n.Get("Store screen recording", "112f75f7d9cc"),AutoSize=true};
    private readonly NumericUpDown width=new(){Minimum=0,Maximum=3840,Increment=10,Width=90,AccessibleName=I18n.Get("Virtual app width in pixels", "3a7f799260fe")};
    private readonly NumericUpDown appHeight=new(){Minimum=0,Maximum=3840,Increment=10,Width=90,AccessibleName=I18n.Get("Virtual app height in pixels", "3c7beeb252a8")};
    private readonly NumericUpDown density=new(){Minimum=0,Maximum=960,Width=75,AccessibleName=I18n.Get("Virtual app pixel density", "931fdff4e3d0")};
    private readonly NumericUpDown minutes=new(){Minimum=1,Maximum=240,Value=60,Width=75,AccessibleName=I18n.Get("Maximum reflection time in minutes", "ef7336409689")};
    private readonly NumericUpDown maximum=new(){Minimum=1,Maximum=131072,Value=4096,Width=95,AccessibleName=I18n.Get("Uptake limit in MiB", "bcb817b27618")};
    private readonly Label identity=new(){Dock=DockStyle.Fill,AutoSize=true,AccessibleName=I18n.Get("Xiaomi account identity", "f4c552140a12")};
    private readonly Label status=new(){Dock=DockStyle.Fill,AutoSize=true,AccessibleName=I18n.Get("Xiaomi screen status", "d1fa6abc3e23")};
    internal XiaomiMirrorWindow(Engine engine,WindowsDirectEndpoint? endpoint=null,int? peerPort=null)
    {
        this.engine=engine;ServicesWindow.Style(this,I18n.Get("Xiaomi HyperConnect · screen", "5b007ef90190"),new Size(850,475));
        MinimumSize=new Size(640,430);
        var root=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=1,RowCount=10,Padding=new Padding(12),AutoScroll=true};
        for(int i=0;i<10;i++)root.RowStyles.Add(new RowStyle(i==8?SizeType.Percent:SizeType.AutoSize,i==8?100:0));
        var login=MainWindow.Button(I18n.Get("Signing up for Xiaomi account …", "2683dd7cff71"));root.Controls.Add(Bar(identity,login),0,0);
        root.Controls.Add(Bar(adapter,peer,new Label{Text="Port",AutoSize=true},port,device),0,1);
        height.Items.AddRange(["720p","1080p"]);height.SelectedIndex=0;
        root.Controls.Add(Bar(name,height,minutes,new Label{Text=I18n.Get("Minutes", "135cc4d303fb"),AutoSize=true}),0,2);
        root.Controls.Add(onlyApp,0,3);root.Controls.Add(package,0,4);
        root.Controls.Add(Bar(new Label{Text=I18n.Get("App-width", "f2b4a3c9ee4f"),AutoSize=true},width,new Label{Text=I18n.Get("Height", "a4d8c3470ca7"),AutoSize=true},appHeight,
            new Label{Text=I18n.Get("Density (0 = automatic)", "6de64ca61933"),AutoSize=true},density,phoneIme),0,5);
        root.Controls.Add(input,0,6);root.Controls.Add(Bar(record,maximum,new Label{Text=I18n.Get("MIB maximum", "eaa7567cc777"),AutoSize=true}),0,7);
        root.Controls.Add(status,0,8);
        var start=MainWindow.Button(I18n.Get("Open the screen …", "63d40b1ecc18"),true);var close=MainWindow.Button(I18n.Get("Close", "b808f6e97075"));close.DialogResult=DialogResult.Cancel;
        root.Controls.Add(Bar(start,close),0,9);Controls.Add(root);CancelButton=close;
        foreach(var item in Engine.DeviceLinkAdapters().Where(item=>!item.Address.Contains(':')))adapter.Items.Add(new AdapterChoice(item));
        if(adapter.Items.Count>0)adapter.SelectedIndex=0;
        if(endpoint!=null)
        {
            for(int i=0;i<adapter.Items.Count;i++)
                if(adapter.Items[i] is AdapterChoice choice&&choice.Value.Id==endpoint.AdapterId&&choice.Value.Address==endpoint.Adapter)
                {adapter.SelectedIndex=i;break;}
            peer.Text=endpoint.Peer;
        }
        if(peerPort is >=1 and <=65535)port.Value=peerPort.Value;
        onlyApp.CheckedChanged+=(_,_)=>RefreshOptions();record.CheckedChanged+=(_,_)=>RefreshOptions();
        login.Click+=(_,_)=>{using var dialog=new XiaomiLyraLoginWindow(engine);dialog.ShowDialog(this);RefreshIdentity();};
        start.Click+=(_,_)=>Start();
        RefreshIdentity();RefreshOptions();
    }
    private static FlowLayoutPanel Bar(params Control[] controls)
    {var bar=new FlowLayoutPanel{Dock=DockStyle.Fill,AutoSize=true,WrapContents=true};bar.Controls.AddRange(controls);return bar;}
    private void RefreshIdentity()
    {
        var account=engine.XiaomiLyraIdentityStatus(false);
        identity.Text=account.Available?(I18n.Get("Xiaomi account ·", "2c9a399bbc02") + " ")+account.DeviceId:I18n.Get("Create a Xiaomi account", "773ca6916bb9");
    }
    private void RefreshOptions()
    {
        package.Enabled=width.Enabled=appHeight.Enabled=density.Enabled=phoneIme.Enabled=onlyApp.Checked;
        maximum.Enabled=record.Checked;
    }
    private void Start()
    {
        if(LocalUsers.Locked||LocalSessionGuard.Covered)return;
        try
        {
            if(adapter.SelectedItem is not AdapterChoice choice)throw new FormatException(I18n.Get("Select a local adapter.", "acd80439d2b0"));
            if(onlyApp.Checked&&string.IsNullOrWhiteSpace(package.Text))throw new FormatException(I18n.Get("Enter an Android app package identifier.", "54b8092a1a08"));
            string? path=null;
            if(record.Checked)
            {
                using var picker=new SaveFileDialog{Filter="MPEG-Transportstrom|*.ts",DefaultExt="ts",AddExtension=true,OverwritePrompt=false};
                if(picker.ShowDialog(this)!=DialogResult.OK)return;path=picker.FileName;
            }
            var request=new XiaomiMirrorRequest(choice.Value.Address,peer.Text.Trim(),(int)port.Value,name.Text,
                onlyApp.Checked?package.Text:null,onlyApp.Checked?(int)width.Value:0,onlyApp.Checked?(int)appHeight.Value:0,
                onlyApp.Checked?(int)density.Value:0,onlyApp.Checked&&phoneIme.Checked,height.SelectedIndex==0?720:1080,
                (int)minutes.Value,input.Checked,device.Text,path,(long)maximum.Value*1048576,choice.Value.Id);
            var review=engine.PreviewXiaomiMirror(request);
            if(MessageBox.Show(this,review.Peer+":"+review.Port+"\n"+(review.Package??I18n.Get("Total screen", "dde2f3bd4525"))+
                (review.Input?("\n" + I18n.Get("control back can be activated.", "3a03366352a1")):"")+(review.RecordingPath==null?"":("\n" + I18n.Get("Recording:", "844328bb700b") + " ")+review.RecordingPath),
                "Xiaomi-Bildschirmfreigabe",MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
            ShowReviewed(this,engine,new(Storage.Root,request with{Revision=review.Revision,Confirm=true}));
            status.Text=Describe(engine.XiaomiMirrorCurrent());
        }
        catch(Exception error)when(error is not OutOfMemoryException){status.Text=I18n.Display(error.Message);}
    }
    internal static string Describe(XiaomiMirrorStatus current)
    {
        string description=current.Issue??(current.State switch
        {
            "connecting"=>I18n.Get("Connecting Xiaomi device", "dfca1df61b64"),"negotiating"=>I18n.Get("Screen sharing agreed", "c8ba82be3f9f"),"negotiating-video"=>I18n.Get("Connecting image and sound", "a4d62df9472f"),
            "receiving"=>(current.Width>0?current.Width+" × "+current.Height+" · ":"")+current.Packets.ToString("N0")+(" " + I18n.Get("Packages ·", "a47711917185") + " ")+
                current.Lost.ToString("N0")+(" " + I18n.Get("Lost ·", "94ba1a5ebcaa") + " ")+current.Restarts+" Medienwechsel",
            "closing"=>I18n.Get("Close Screen Sharing", "eb3ba3480ec8"),"ended"=>I18n.Get("Screen sharing ended", "6e334f43b9c2"),"failed"=>I18n.Get("Connection failed", "9f5c81a587e0"),_=>"Ready"
        });
        if(current.Recording!=null)description+=" · "+MiracastWindow.DescribeRecording(current.Recording);
        return description;
    }
    internal static void ShowReviewed(Form owner,Engine engine,XiaomiMirrorLaunch launch)
    {
        if(LocalUsers.Locked||LocalSessionGuard.Covered||Storage.Root!=launch.Profile)return;
        using var preview=new TheaterPlayerPreview("Xiaomi HyperConnect · "+(launch.Request.Package??launch.Request.Peer),
            (sink,token)=>engine.PlayXiaomiMirror(launch,sink,token),lowLatency:true,
            telemetry:()=>Describe(engine.XiaomiMirrorCurrent()),startupSeconds:150);
        XiaomiMirrorInputWindow? controls=null;
        if(launch.Request.Input)preview.AddToolButton(I18n.Get("Backward control", "241ef01fd190"),I18n.Get("Xiaomi mouse, touch and keyboard open", "0b1234dae73a"),()=>
        {
            if(controls is {IsDisposed:false}){controls.Activate();return;}
            var current=engine.XiaomiMirrorCurrent();
            if(current.Id==null||!current.Input||current.State!="receiving")
            {MessageBox.Show(preview,I18n.Get("The screen control is not yet ready.", "7794dcb77349"),"Xiaomi HyperConnect");return;}
            controls=new XiaomiMirrorInputWindow(engine,current.Id);controls.Show(preview);
        });
        preview.ShowDialog(owner);controls?.Dispose();
    }
}
