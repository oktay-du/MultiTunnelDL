using MultiTunnelDL.Core;

internal sealed class XiaomiCameraWindow:Form
{
    private sealed record AdapterChoice(LocalLinkAdapter Value)
    {public override string ToString()=>Value.Name+" · "+Value.Address;}
    private sealed record HardwareChoice(XiaomiCameraDevice Value)
    {public override string ToString()=>Value.Index+" · "+(Value.Name.Length==0?Value.Id:Value.Name)+" · "+Value.Owner;}
    private readonly Engine engine;
    private readonly ComboBox adapters=new(){Width=280,DropDownStyle=ComboBoxStyle.DropDownList,AccessibleName="Xiaomi-Kameraadapter"};
    private readonly TextBox peer=new(){Width=150,PlaceholderText=I18n.Get("Telephone IP", "f5e7dd567af2"),AccessibleName=I18n.Get("Xiaomi phone address", "f9bf4b9a6ac3")};
    private readonly NumericUpDown port=new(){Maximum=65535,Width=80,AccessibleName=I18n.Get("Announced Lyra port", "f8ea9b24c465")};
    private readonly TextBox device=new(){Width=140,PlaceholderText=I18n.Get("Device ID (optional)", "c9aeadb89342"),MaxLength=8,AccessibleName=I18n.Get("Xiaomi device identifier", "d9044ef0ae3c")};
    private readonly ComboBox hardware=new(){Dock=DockStyle.Fill,DropDownStyle=ComboBoxStyle.DropDownList,AccessibleName=I18n.Get("Offered Xiaomi camera hardware", "edda6b398a70")};
    private readonly NumericUpDown index=new(){Maximum=63,Width=70,AccessibleName="Hardwareindex"};
    private readonly NumericUpDown camera=new(){Maximum=15,Width=70,AccessibleName=I18n.Get("Camera index of the mobile device", "387f1bdcecf2")};
    private readonly ComboBox resolution=new(){Width=150,DropDownStyle=ComboBoxStyle.DropDownList,AccessibleName=I18n.Get("Camera resolution", "6d6528c6de9a")};
    private readonly NumericUpDown minutes=new(){Minimum=1,Maximum=240,Value=30,Width=65,AccessibleName=I18n.Get("Camera release time in minutes", "c393d4ac4d67")};
    private readonly NumericUpDown limit=new(){Minimum=1,Maximum=131072,Value=4096,Width=100,AccessibleName=I18n.Get("Uptake limit in MiB", "bcb817b27618")};
    private readonly CheckBox recording=new(){Text=I18n.Get("Save camera recordings", "6f2cda16471e"),AutoSize=true};
    private readonly Label status=new(){Dock=DockStyle.Fill,AutoSize=true,UseMnemonic=false,AccessibleName=I18n.Get("Xiaomi camera status", "14a0a2f056fb")};
    private readonly Button find=MainWindow.Button(I18n.Get("Checking cameras …", "d53ab2fc972e"),true),play=MainWindow.Button(I18n.Get("Opening the camera …", "f1cb68c317f7"),true),
        cancel=MainWindow.Button(I18n.Get("Cancel", "f7ff1178af20"));
    private CancellationTokenSource? inspection;
    internal XiaomiCameraWindow(Engine engine,WindowsDirectEndpoint? endpoint=null,int? peerPort=null)
    {
        this.engine=engine;ServicesWindow.Style(this,"Xiaomi HyperConnect · Telefonkamera",new Size(790,405));
        MinimumSize=new Size(615,350);
        var grid=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=1,RowCount=7,Padding=new Padding(10)};
        for(int i=0;i<7;i++)grid.RowStyles.Add(new RowStyle(i==5?SizeType.Percent:SizeType.AutoSize,i==5?100:0));
        var login=MainWindow.Button(I18n.Get("Xiaomi account …", "7c304d63535d"));grid.Controls.Add(Bar(adapters,peer,port,device,login),0,0);
        grid.Controls.Add(Bar(find,cancel),0,1);grid.Controls.Add(hardware,0,2);
        resolution.Items.AddRange(["640 × 480","1280 × 720","1920 × 1080"]);resolution.SelectedIndex=1;
        grid.Controls.Add(Bar(new Label{Text="Hardwareindex",AutoSize=true},index,new Label{Text=I18n.Get("Camera (0–15)", "5cca8ff3db50"),AutoSize=true},
            camera,resolution,minutes,new Label{Text=I18n.Get("Minutes", "135cc4d303fb"),AutoSize=true}),0,3);
        grid.Controls.Add(Bar(recording,limit,new Label{Text=I18n.Get("MIB maximum", "eaa7567cc777"),AutoSize=true}),0,4);
        grid.Controls.Add(status,0,5);
        var close=MainWindow.Button(I18n.Get("Close", "b808f6e97075"));close.DialogResult=DialogResult.Cancel;grid.Controls.Add(Bar(play,close),0,6);
        Controls.Add(grid);CancelButton=close;
        foreach(var value in Engine.DeviceLinkAdapters().Where(item=>!item.Address.Contains(':')))adapters.Items.Add(new AdapterChoice(value));
        if(adapters.Items.Count>0)adapters.SelectedIndex=0;
        if(endpoint!=null)
        {
            peer.Text=endpoint.Peer;
            for(int i=0;i<adapters.Items.Count;i++)
                if(adapters.Items[i] is AdapterChoice chosen&&chosen.Value.Id==endpoint.AdapterId&&chosen.Value.Address==endpoint.Adapter)
                {adapters.SelectedIndex=i;break;}
        }
        if(peerPort is >=1 and <=65535)port.Value=peerPort.Value;
        hardware.SelectedIndexChanged+=(_,_)=>{if(hardware.SelectedItem is HardwareChoice chosen)index.Value=chosen.Value.Index;};
        peer.TextChanged+=(_,_)=>hardware.Items.Clear();port.ValueChanged+=(_,_)=>hardware.Items.Clear();adapters.SelectedIndexChanged+=(_,_)=>hardware.Items.Clear();
        recording.CheckedChanged+=(_,_)=>limit.Enabled=recording.Checked;limit.Enabled=false;
        login.Click+=(_,_)=>{using var dialog=new XiaomiLyraLoginWindow(engine);dialog.ShowDialog(this);};
        find.Click+=async(_,_)=>await Inspect();cancel.Click+=(_,_)=>inspection?.Cancel();play.Click+=(_,_)=>Play();
        FormClosed+=(_,_)=>inspection?.Cancel();cancel.Enabled=false;
        status.Text=I18n.Get("Select the phone and announced Lyra port.", "cb4da575abbe");
    }
    private static FlowLayoutPanel Bar(params Control[] controls)
    {var panel=new FlowLayoutPanel{Dock=DockStyle.Fill,AutoSize=true,WrapContents=true};panel.Controls.AddRange(controls);return panel;}
    private XiaomiCameraRequest Request(string? path=null)
    {
        if(adapters.SelectedItem is not AdapterChoice choice)throw new FormatException(I18n.Get("Select a local IPv4 adapter.", "9409647572ca"));
        var (width,height)=resolution.SelectedIndex switch{0=>(640,480),2=>(1920,1080),_=>(1280,720)};
        string? id=hardware.SelectedItem is HardwareChoice item&&item.Value.Index==(int)index.Value?item.Value.Id:null;
        return new(choice.Value.Address,peer.Text.Trim(),(int)port.Value,(int)index.Value,(int)camera.Value,width,height,(int)minutes.Value,
            HardwareId:id,DeviceId:device.Text,RecordingPath:path,MaximumRecordingBytes:(long)limit.Value*1048576,AdapterId:choice.Value.Id);
    }
    private async Task Inspect()
    {
        if(inspection!=null||LocalUsers.Locked||LocalSessionGuard.Covered)return;
        try
        {
            var request=Request();var review=engine.PreviewXiaomiCamera(request);
            if(MessageBox.Show(this,(I18n.Get("Camera list of the selected Xiaomi device", "0b6a140307e6") + " ")+review.Peer+(" " + I18n.Get("Retrieve?", "2af09aad376e")),
                "Checking cameras",MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
            using var pending=inspection=new CancellationTokenSource();
            find.Enabled=play.Enabled=adapters.Enabled=peer.Enabled=port.Enabled=device.Enabled=false;cancel.Enabled=true;
            status.Text=I18n.Get("Xiaomi camera hardware is queried …", "0989b242a830");
            var result=await engine.InspectXiaomiCamera(request with{Revision=review.Revision,Confirm=true},pending.Token);
            if(IsDisposed||LocalUsers.Locked||LocalSessionGuard.Covered)return;
            hardware.Items.Clear();device.Text=result.DeviceId;
            foreach(var item in result.Devices)hardware.Items.Add(new HardwareChoice(item));
            if(hardware.Items.Count>0)hardware.SelectedIndex=0;
            status.Text=result.PeerName+" · "+result.Devices.Length+" Hardwareangebote";
        }
        catch(OperationCanceledException){if(!IsDisposed)status.Text=I18n.Get("Camera interrogation is over.", "0a52a6b1fc9f");}
        catch(Exception error)when(error is not OutOfMemoryException){if(!IsDisposed)status.Text=I18n.Display(error.Message);}
        finally
        {
            inspection=null;
            if(!IsDisposed){find.Enabled=play.Enabled=adapters.Enabled=peer.Enabled=port.Enabled=device.Enabled=true;cancel.Enabled=false;}
        }
    }
    private void Play()
    {
        if(LocalUsers.Locked||LocalSessionGuard.Covered)return;
        try
        {
            string? path=null;
            if(recording.Checked)
            {
                using var picker=new SaveFileDialog{Filter="Matroska-Video|*.mkv",DefaultExt="mkv",AddExtension=true,OverwritePrompt=false};
                if(picker.ShowDialog(this)!=DialogResult.OK)return;path=picker.FileName;
            }
            var request=Request(path);var review=engine.PreviewXiaomiCamera(request);
            if(MessageBox.Show(this,(I18n.Get("Camera of the selected phone", "a1b59e52205e") + " ")+review.Peer+(" " + I18n.Get("Opening?", "c9e832413e9d") + "\n")+review.Width+" × "+review.Height+
                "\n"+(review.HardwareId??"Hardware "+review.HardwareIndex)+(" " + I18n.Get("· Camera", "90c9bacdad8d") + " ")+review.CameraId+
                (path==null?"":("\n" + I18n.Get("Recording:", "844328bb700b") + " ")+path),"Xiaomi-Telefonkamera",MessageBoxButtons.YesNo,
                MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
            ShowReviewed(this,engine,new(Storage.Root,request with{Revision=review.Revision,Confirm=true}));
            status.Text=Describe(engine.XiaomiCameraCurrent());
        }
        catch(Exception error)when(error is not OutOfMemoryException){status.Text=I18n.Display(error.Message);}
    }
    internal static string Describe(XiaomiCameraStatus current)
    {
        string message=current.Issue??(current.State switch
        {
            "connecting"=>I18n.Get("Connecting Xiaomi device", "dfca1df61b64"),"discovering"=>I18n.Get("Loading camera list", "19c345be6d21"),"binding"=>I18n.Get("Assigning camera", "6d9df5fc30e6"),"waiting-video"=>I18n.Get("Wait for camera image", "a8bcd11ace88"),
            "playing"=>current.Width+" × "+current.Height+" · "+current.Codec+" · "+current.Frames.ToString("N0")+(" " + I18n.Get("Images ·", "92913c4f0b23") + " ")+current.Gaps.ToString("N0")+(" " + I18n.Get("Gaps", "3bdb092450ef")),
            "closing"=>I18n.Get("Camera closed", "302e993f314c"),"ended"=>I18n.Get("Camera closed", "1e5e7ad46417"),"failed"=>I18n.Get("Camera could not be opened", "489102d5906b"),_=>"Ready"
        });
        if(current.Recording!=null)message+=" · "+MiracastWindow.DescribeRecording(current.Recording);
        return message;
    }
    internal static void ShowReviewed(Form owner,Engine engine,XiaomiCameraLaunch launch)
    {
        if(LocalUsers.Locked||LocalSessionGuard.Covered||Storage.Root!=launch.Profile)return;
        using var preview=new TheaterPlayerPreview("Xiaomi-Telefonkamera · "+launch.Request.Peer,
            (sink,token)=>engine.PlayXiaomiCamera(launch,sink,token),lowLatency:true,telemetry:()=>Describe(engine.XiaomiCameraCurrent()),startupSeconds:185);
        preview.ShowDialog(owner);
    }
}
