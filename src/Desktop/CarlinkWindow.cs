using MultiTunnelDL.Core;

internal sealed class CarlinkWindow:Form
{
    private sealed record Choice(CarlinkUsbDevice Device)
    {public override string ToString()=>FormattableString.Invariant($"CPC200 · {Device.Vendor:X4}:{Device.Product:X4} · USB {Device.Bus}/{Device.Address} · {Device.PortPath}");}
    private sealed record MicChoice(WebRtcCaptureDevice Device)
    {public override string ToString()=>Device.Name;}
    private readonly Engine engine;
    private readonly TextBox library=new(){Dock=DockStyle.Fill,ReadOnly=true,AccessibleName=I18n.Get("Local USB runtime", "6ce5aa9f9f77")};
    private readonly ComboBox devices=new(){Dock=DockStyle.Fill,DropDownStyle=ComboBoxStyle.DropDownList,AccessibleName=I18n.Get("Selected Carlinkit USB adapter", "b5fbd4dafd2b")};
    private readonly NumericUpDown width=new(){Minimum=800,Maximum=4096,Increment=2,Value=1280,Width=90,AccessibleName="Projektionsbreite"},
        height=new(){Minimum=480,Maximum=2160,Increment=2,Value=720,Width=90,AccessibleName=I18n.Get("Projection height", "dd0fef3777ef")},
        dpi=new(){Minimum=100,Maximum=320,Increment=10,Value=160,Width=75,AccessibleName=I18n.Get("Pixel density", "2252af57d6d8")},
        minutes=new(){Minimum=1,Maximum=240,Value=60,Width=75,AccessibleName=I18n.Get("Session time in minutes", "419ea01693a4")},
        maximum=new(){Minimum=1,Maximum=1048576,Value=4096,Width=95,AccessibleName="Aufnahmelimit in MiB"};
    private readonly ComboBox fps=new(){DropDownStyle=ComboBoxStyle.DropDownList,Width=80,AccessibleName=I18n.Get("frame rate", "0e61c8b851e6")},
        touchMode=new(){DropDownStyle=ComboBoxStyle.DropDownList,Width=150,AccessibleName=I18n.Get("Touch protocol", "85fc07aa133b")};
    private readonly ComboBox microphones=new(){DropDownStyle=ComboBoxStyle.DropDownList,Width=255,AccessibleName=I18n.Get("Microphone for USB projection", "1a2e46400aad")};
    private readonly CheckBox micEnabled=new(){Text=I18n.Get("Sharing microphone for calls and voice assistant", "eeae602d2f89"),AutoSize=true};
    private readonly CheckBox audio=new(){Text=I18n.Get("Play sound from the adapter", "9de6ed557362"),Checked=true,AutoSize=true},
        input=new(){Text=I18n.Get("Allow touch and media control", "7771b4a4382f"),AutoSize=true},
        display=new(){Text=I18n.Get("Setting display parameters on the adapter", "ea986a68c06c"),AutoSize=true},
        night=new(){Text=I18n.Get("Night mode", "f77464c4c39d"),AutoSize=true,Enabled=false},
        recording=new(){Text=I18n.Get("Recording image and sound", "1f0dab3c89f5"),AutoSize=true};
    private readonly Label status=new(){Dock=DockStyle.Fill,UseMnemonic=false,AccessibleName="Carlinkit-Status"};
    private readonly CancellationTokenSource lifetime=new();
    private bool busy;
    internal CarlinkWindow(Engine engine)
    {
        this.engine=engine;ServicesWindow.Style(this,I18n.Get("USB projection · CarPlay / Android Auto", "c6974b8656d8"),new Size(790,510));MinimumSize=new Size(610,430);
        var layout=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=2,RowCount=9,AutoScroll=true,Padding=new Padding(12)};
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,160));layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
        for(int i=0;i<8;i++)layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));layout.RowStyles.Add(new RowStyle(SizeType.Percent,100));
        FlowLayoutPanel Bar(params Control[] fields){var row=new FlowLayoutPanel{Dock=DockStyle.Fill,AutoSize=true,WrapContents=true};row.Controls.AddRange(fields);return row;}
        void Row(int index,string label,Control field){layout.Controls.Add(new Label{Text=label,AutoSize=true,Anchor=AnchorStyles.Left},0,index);layout.Controls.Add(field,1,index);}
        var select=MainWindow.Button(I18n.Get("Select …", "bdf6776cc67c"));var inspect=MainWindow.Button(I18n.Get("Display USB devices", "93944dbd9315"));
        var start=MainWindow.Button(I18n.Get("Opening projection …", "1b2f4cc67e66"),true);
        var close=MainWindow.Button(I18n.Get("Close", "b808f6e97075"));close.DialogResult=DialogResult.Cancel;
        var libraryRow=new TableLayoutPanel{Dock=DockStyle.Fill,AutoSize=true,ColumnCount=2};
        libraryRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));libraryRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        libraryRow.Controls.Add(library,0,0);libraryRow.Controls.Add(select,1,0);
        Row(0,I18n.Get("USB runtime", "c07b743f50b8"),libraryRow);Row(1,"Adapter",devices);Row(2,I18n.Get("Device selection", "d2e96d3a753d"),Bar(inspect));
        fps.Items.AddRange(["24","25","30","50","60"]);fps.SelectedIndex=2;
        touchMode.Items.AddRange([I18n.Get("Automatic", "4c2a3993c15d"),I18n.Get("Single contact", "1858b1ffc6bb"),"Mehrfinger"]);touchMode.SelectedIndex=0;
        Row(3,I18n.Get("Display", "2e2f6d648fdd"),Bar(width,new Label{Text="×",AutoSize=true},height,new Label{Text="fps",AutoSize=true},fps,
            new Label{Text=I18n.Get("Minutes", "135cc4d303fb"),AutoSize=true},minutes));
        Row(4,I18n.Get("Operation", "53acb89de7b5"),Bar(audio,input,touchMode));Row(5,I18n.Get("Adaptor indicator", "3b43c639e679"),Bar(display,dpi,night));
        var listMics=MainWindow.Button(I18n.Get("Display recording equipment", "da8c06cecb7b"));
        Row(6,I18n.Get("Microphone", "303d5cc736fb"),Bar(micEnabled,microphones,listMics));
        Row(7,I18n.Get("Recording", "57b7a97b5795"),Bar(recording,maximum,new Label{Text="MiB",AutoSize=true},start,close));
        layout.Controls.Add(status,0,8);layout.SetColumnSpan(status,2);Controls.Add(layout);CancelButton=close;
        touchMode.Enabled=false;maximum.Enabled=false;dpi.Enabled=false;
        input.CheckedChanged+=(_,_)=>touchMode.Enabled=input.Checked;
        display.CheckedChanged+=(_,_)=>{dpi.Enabled=night.Enabled=display.Checked;if(!display.Checked)night.Checked=false;};
        recording.CheckedChanged+=(_,_)=>maximum.Enabled=recording.Checked;
        microphones.Enabled=false;
        micEnabled.CheckedChanged+=(_,_)=>microphones.Enabled=micEnabled.Checked&&!busy;
        listMics.Click+=async(_,_)=>await InspectMicrophones();
        var runtime=engine.AppleMirrorTools();library.Text=runtime.Library??"";
        status.Text=I18n.Get("Connect compatible CPC200 CCPA/AutoKit USB adapter. The mobile device couples to the adapter.", "9252bd0f0373");
        if(runtime.Library==null)status.Text+=" "+runtime.Issue;
        select.Click+=(_,_)=>{using var chooser=new OpenFileDialog{Title=I18n.Get("Compatible USB runtime", "e61270bd59aa"),Filter="libusb-1.0.dll|libusb-1.0.dll",CheckFileExists=true};
            if(chooser.ShowDialog(this)==DialogResult.OK){library.Text=chooser.FileName;devices.Items.Clear();}};
        inspect.Click+=async(_,_)=>await Inspect();
        start.Click+=(_,_)=>Start();
        FormClosing+=(_,_)=>lifetime.Cancel();FormClosed+=(_,_)=>lifetime.Dispose();
    }
    private bool Confirm(string message)=>MessageBox.Show(this,message,"USB projection",MessageBoxButtons.YesNo,MessageBoxIcon.Question,
        MessageBoxDefaultButton.Button2)==DialogResult.Yes;
    private string? Library=>library.TextLength==0?null:library.Text;
    private async Task Inspect()
    {
        if(busy||LocalSessionGuard.Covered||LocalUsers.Locked||!Confirm(I18n.Get("Show compatible local USB projection adapters?", "399cc8d74d8c")))return;
        busy=true;devices.Enabled=false;
        try
        {
            var rows=await engine.CarlinkDevices(new(Library,true),lifetime.Token);
            if(IsDisposed)return;
            devices.Items.Clear();devices.Items.AddRange(rows.Select(row=>new Choice(row)).Cast<object>().ToArray());
            if(devices.Items.Count>0)devices.SelectedIndex=0;
            status.Text=rows.Length==0?I18n.Get("No compatible adapter with accessible USB bulk interface found.", "d8b3b46160d7"):rows.Length+(" " + I18n.Get("compatible USB adapters.", "c6c3132ea6ec"));
        }
        catch(Exception error)when(error is not OutOfMemoryException){if(!IsDisposed)status.Text=I18n.Display(error.Message);}
        finally{busy=false;if(!IsDisposed)devices.Enabled=true;}
    }
    private void Start()
    {
        if(busy||LocalSessionGuard.Covered||LocalUsers.Locked)return;
        try
        {
            if(devices.SelectedItem is not Choice choice)throw new FormatException(I18n.Get("Select a previously displayed USB adapter.", "090576a2f324"));
            string? capture=null;
            if(recording.Checked)
            {
                using var save=new SaveFileDialog{Title=I18n.Get("Accept USB projection", "f5342ad5085a"),Filter="Matroska|*.mkv",FileName="USB projection-"+DateTime.Now.ToString("yyyy-MM-dd-HH-mm")+".mkv",
                    OverwritePrompt=false,AddExtension=true,DefaultExt="mkv"};
                if(save.ShowDialog(this)!=DialogResult.OK)return;capture=save.FileName;
            }
            string? microphone=null;
            if(micEnabled.Checked)
                microphone=(microphones.SelectedItem as MicChoice)?.Device.Id??throw new FormatException(I18n.Get("Select a microphone.", "1ddb2369c8d8"));
            var request=new CarlinkRequest(choice.Device.Id,Library,(int)width.Value,(int)height.Value,int.Parse((string)fps.SelectedItem!),
                (int)minutes.Value,audio.Checked,input.Checked,touchMode.SelectedIndex switch{1=>"single",2=>"multi",_=>"auto"},
                display.Checked,(int)dpi.Value,night.Checked,capture,(long)maximum.Value*1024*1024,MicrophoneDevice:microphone);
            var preview=engine.PreviewCarlink(request);
            if(!Confirm((I18n.Get("Open the projection via the selected USB adapter?", "9b9edd3be573") + "\n")+choice+"\n"+preview.Width+" × "+preview.Height+" · "+preview.Fps+" fps"+
                (preview.Input?("\n" + I18n.Get("Allow touch and media control.", "d8697fa63e7c")):"")+
                (preview.DisplayParameters?("\n" + I18n.Get("Set the temporary display parameters of the USB adapter.", "2940943ab133")):"")+
                (preview.RecordingPath==null?"":("\n" + I18n.Get("Recording in", "67f3f3ef7733") + " ")+preview.RecordingPath)))return;
            ShowReviewed(this,engine,new(Storage.Root,request with{Revision=preview.Revision,Confirm=true}));
            status.Text=Describe(engine.CarlinkCurrent());
        }
        catch(Exception error)when(error is not OutOfMemoryException){status.Text=I18n.Display(error.Message);}
    }
    private async Task InspectMicrophones()
    {
        if(busy||LocalSessionGuard.Covered||LocalUsers.Locked||!Confirm(I18n.Get("Show local recording equipment?", "f6ec926fd327")))return;
        busy=true;microphones.Enabled=false;
        try
        {
            var devices=await engine.ReadCarlinkMicrophones(new(true),lifetime.Token);
            if(IsDisposed)return;
            microphones.Items.Clear();microphones.Items.AddRange(devices.Select(device=>new MicChoice(device)).Cast<object>().ToArray());
            if(microphones.Items.Count==1)microphones.SelectedIndex=0;
            status.Text=devices.Length==0?I18n.Get("No recording devices available. Check FFmpeg and Windows microphone access.", "3d496f91fdc3"):devices.Length+(" " + I18n.Get("Recording equipment available.", "56b5d78b53fb"));
        }
        catch(Exception error)when(error is not OutOfMemoryException){if(!IsDisposed)status.Text=I18n.Display(error.Message);}
        finally{busy=false;if(!IsDisposed)microphones.Enabled=micEnabled.Checked;}
    }
    internal static string Describe(CarlinkStatus status)
    {
        string text=status.Issue??(status.State switch
        {
            "opening"=>I18n.Get("USB adapter opens …", "a6016e989929"),"waiting-phone"=>I18n.Get("Wait for a coupled mobile device …", "588e32c91f5d"),
            "connecting-phone"=>I18n.Get("Mobile device connects …", "aed0923617a7"),"waiting-pairing"=>"Kopplungscode "+status.Pin+(" " + I18n.Get("Confirm on the mobile device.", "f98c9583723c")),
            "waiting-video"=>I18n.Get("Wait for the projection …", "51446706892d"),"streaming"=>(status.Phone??I18n.Get("USB projection", "cdadf7ac8274"))+
                $" · {status.Width} × {status.Height} · {status.Frames:N0} Images · {status.AudioPackets:N0} Audiopakete · {status.Gaps:N0} Gaps",
            "ended"=>I18n.Get("USB projection is finished.", "221de52a2501"),_=>I18n.Get("Ready.", "3fd371040d28")
        });
        if(status.Firmware!=null)text+=" · "+status.Firmware;
        if(status.Title!=null)text+=" · "+status.Title+(status.Artist==null?"":" · "+status.Artist);
        if(status.Recording!=null)text+=" · "+MiracastWindow.DescribeRecording(status.Recording);
        if(status.Microphone is {} mic)text+=(" " + I18n.Get("· microphone", "a96c3d3f381a") + " ")+(mic.Issue??(!mic.Enabled?"stumm":mic.Capturing?
            $"active (){mic.SampleRate/1000} kHz)":mic.Requested?"startet":"bereit"));
        return text;
    }
    internal static void ShowReviewed(Form owner,Engine engine,CarlinkLaunch launch)
    {
        if(LocalSessionGuard.Covered||LocalUsers.Locked||Storage.Root!=launch.Root)return;
        if(launch.Request.MicrophoneDevice!=null)
        {
            var review=engine.PreviewCarlink(launch.Request);
            if(MessageBox.Show(owner,(I18n.Get("Microphone", "303d5cc736fb") + " ")+review.MicrophoneName+(" " + I18n.Get("Sharing for the selected USB projection?", "794734b0a4c5") + "\n")+
                I18n.Get("The sound recording starts when the phone requests, and can be stopped in the player.", "eb71c0c9441f"),
                "USB projection · microphone",MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
        }
        using var preview=new TheaterPlayerPreview(I18n.Get("USB projection", "cdadf7ac8274"),(sink,token)=>engine.PlayReviewedCarlink(launch,sink,token),
            lowLatency:true,telemetry:()=>Describe(engine.CarlinkCurrent()),startupSeconds:175);
        CarlinkInputWindow? controller=null;
        if(launch.Request.MicrophoneDevice!=null)preview.AddToolButton(I18n.Get("Microphone", "303d5cc736fb"),I18n.Get("Mute or share USB projection microphone", "d608ed52e4de"),()=>
        {
            var current=engine.CarlinkCurrent();
            if(current.Id==null||current.Microphone==null)return;
            bool enable=!current.Microphone.Enabled;
            if(enable&&MessageBox.Show(preview,"Releasing the microphone?","USB projection",MessageBoxButtons.YesNo,
                MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
            _=ToggleMicrophone(engine,current.Id,enable,preview);
        });
        if(launch.Request.Input)preview.AddToolButton(I18n.Get("Remote control", "5bca6448743e"),I18n.Get("Controlling USB projection", "9c27e74d3913"),()=>
        {
            if(controller is {IsDisposed:false}){controller.Activate();return;}
            var current=engine.CarlinkCurrent();
            if(current.Id==null||current.State!="streaming"){MessageBox.Show(preview,I18n.Get("First, the mobile device must be connected.", "2480b0e1ccf6"),I18n.Get("USB projection", "cdadf7ac8274"));return;}
            controller=new CarlinkInputWindow(engine,current.Id,launch.Request.TouchMode);controller.Show(preview);
        });
        preview.ShowDialog(owner);controller?.Dispose();
    }
    private static async Task ToggleMicrophone(Engine engine,string id,bool enabled,Form owner)
    {
        try{await engine.CarlinkInput(new(id,"microphone",Enabled:enabled,Confirm:true),CancellationToken.None);}
        catch(Exception error)when(error is not OutOfMemoryException){if(!owner.IsDisposed)MessageBox.Show(owner,error.Message,I18n.Get("USB projection", "cdadf7ac8274"));}
    }
}
