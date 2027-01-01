using MultiTunnelDL.Core;

internal sealed class AndroidAutoWindow:Form
{
    private sealed record AdapterChoice(LocalLinkAdapter Value)
    {public override string ToString()=>Value.Name+" · "+Value.Address;}
    private sealed record MicChoice(WebRtcCaptureDevice Device)
    {public override string ToString()=>Device.Name;}
    private sealed record UsbChoice(AndroidAutoUsbDevice Device)
    {
        public override string ToString()=>$"USB {Device.Bus}-{Device.PortPath} · {Device.Vendor:X4}:{Device.Product:X4} · "+
            (Device.Accessory?I18n.Get("Accessory ready", "074c34969899"):I18n.Get("Accessory change required", "0d04f9c13f30"));
    }
    private readonly Engine engine;
    private readonly CancellationTokenSource lifetime=new();
    private readonly ComboBox adapter=new(){Dock=DockStyle.Fill,DropDownStyle=ComboBoxStyle.DropDownList,AccessibleName=I18n.Get("Local adapter", "f4ff1fed1e05")},
        resolution=new(){Width=130,DropDownStyle=ComboBoxStyle.DropDownList,AccessibleName=I18n.Get("Projection resolution", "c17e0baf78ce")},
        fps=new(){Width=70,DropDownStyle=ComboBoxStyle.DropDownList,AccessibleName=I18n.Get("frame rate", "0e61c8b851e6")};
    private readonly ComboBox microphones=new(){Width=270,DropDownStyle=ComboBoxStyle.DropDownList,AccessibleName=I18n.Get("Android car microphone", "a7b79542a41b"),Enabled=false};
    private readonly ComboBox transportMode=new(){Width=220,DropDownStyle=ComboBoxStyle.DropDownList,AccessibleName="Android-Auto-Verbindungsart"};
    private readonly ComboBox usbDevices=new(){Width=300,DropDownStyle=ComboBoxStyle.DropDownList,AccessibleName=I18n.Get("Selected Android USB device", "9db097474675")};
    private readonly TextBox usbLibrary=new(){Dock=DockStyle.Fill,ReadOnly=true,PlaceholderText=I18n.Get("Installed USB runtime automatically", "c1788e5b8d75"),AccessibleName=I18n.Get("libusb runtime", "b85ae8e94911")};
    private readonly CheckBox switchAccessory=new(){Text=I18n.Get("Request accessory mode on the selected phone", "c3e6b8dce4c4"),AutoSize=true};
    private readonly CheckBox micEnabled=new(){Text=I18n.Get("Sharing microphone to phone", "4008ec6b55b3"),AutoSize=true};
    private readonly TextBox peer=new(){Dock=DockStyle.Fill,AccessibleName=I18n.Get("IP address of the phone", "bfa5adecdaf8")},
        certificate=new(){Dock=DockStyle.Fill,ReadOnly=true,AccessibleName=I18n.Get("Own PFX device identity", "fdcf2524c951")},
        password=new(){Dock=DockStyle.Fill,UseSystemPasswordChar=true,AccessibleName=I18n.Get("PFX password", "107d1a653d43")},
        fingerprint=new(){Dock=DockStyle.Fill,MaxLength=128,AccessibleName=I18n.Get("SHA-256 of the telephone certificate", "06f33f2ffaae")},
        name=new(){Dock=DockStyle.Fill,Text="MultiTunnelDL Desktop",MaxLength=64,AccessibleName=I18n.Get("Name of the consignee", "a4c99e0c93aa")};
    private readonly NumericUpDown port=new(){Minimum=1,Maximum=65535,Value=5277,Width=95,AccessibleName="Entwicklerport"},
        dpi=new(){Minimum=100,Maximum=320,Increment=10,Value=160,Width=75,AccessibleName=I18n.Get("Pixel density", "2252af57d6d8")},
        minutes=new(){Minimum=1,Maximum=240,Value=60,Width=75,AccessibleName=I18n.Get("Session time in minutes", "419ea01693a4")},
        maximum=new(){Minimum=1,Maximum=1048576,Value=4096,Width=95,AccessibleName="Aufnahmelimit in MiB"};
    private readonly CheckBox audio=new(){Text=I18n.Get("Playing back telephone audio", "9540592b4e3b"),Checked=true,AutoSize=true},
        input=new(){Text=I18n.Get("Allow touch and media control", "7771b4a4382f"),AutoSize=true},
        night=new(){Text=I18n.Get("Night mode", "f77464c4c39d"),AutoSize=true},
        stationary=new(){Text=I18n.Get("Stationary desktop", "5722ebc333cd"),AutoSize=true,Checked=true},
        autoChannels=new(){Text=I18n.Get("Opening channels when needed", "3d1b9a426828"),AutoSize=true,Checked=true},
        encryptedAuth=new(){Text=I18n.Get("Encrypted AuthComplete message", "de86dd3aadc4"),AutoSize=true},
        record=new(){Text=I18n.Get("Recording image and sound", "1f0dab3c89f5"),AutoSize=true};
    private readonly CheckBox mediaInfo=new(){Text=I18n.Get("Music titles and covers", "557cf61a644f"),AutoSize=true},
        navigationInfo=new(){Text="Navigationshinweise",AutoSize=true},
        phoneInfo=new(){Text=I18n.Get("Telephone status", "6fa1982f3d63"),AutoSize=true},
        modernNavigation=new(){Text=I18n.Get("Structured navigation", "88a7f01401f0"),AutoSize=true,Enabled=false};
    private readonly Label status=new(){Dock=DockStyle.Fill,UseMnemonic=false,AccessibleName="Android-Auto-Status"};

    internal AndroidAutoWindow(Engine engine,WindowsDirectEndpoint? endpoint=null)
    {
        this.engine=engine;ServicesWindow.Style(this,I18n.Get("Android Auto · USB or TCP", "854975b1218a"),new Size(880,740));
        MinimumSize=new Size(615,475);
        var layout=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=2,RowCount=17,AutoScroll=true,Padding=new Padding(14)};
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,190));layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
        for(int i=0;i<16;i++)layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent,100));
        FlowLayoutPanel Bar(params Control[] controls)
        {var panel=new FlowLayoutPanel{Dock=DockStyle.Fill,AutoSize=true,WrapContents=true};panel.Controls.AddRange(controls);return panel;}
        void Row(int row,string label,Control field)
        {layout.Controls.Add(new Label{Text=label,AutoSize=true,Anchor=AnchorStyles.Left,UseMnemonic=false},0,row);layout.Controls.Add(field,1,row);}
        var refresh=MainWindow.Button(I18n.Get("Update the adapter", "fab154cbfe29"));refresh.Click+=(_,_)=>RefreshAdapters();
        var choose=MainWindow.Button(I18n.Get("Select PFX …", "753bdf5443f7"));
        choose.Click+=(_,_)=>{using var picker=new OpenFileDialog{Title=I18n.Get("Own Android car device identity", "1c7f2ded5239"),Filter="PKCS#12|*.pfx;*.p12",CheckFileExists=true};
            if(picker.ShowDialog(this)==DialogResult.OK){certificate.Text=picker.FileName;password.Clear();}};
        var files=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=2,AutoSize=true};
        files.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));files.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        files.Controls.Add(certificate,0,0);files.Controls.Add(choose,1,0);
        resolution.Items.AddRange(["800 × 480","1280 × 720","1920 × 1080"]);resolution.SelectedIndex=1;
        fps.Items.AddRange(["30","60"]);fps.SelectedIndex=0;
        transportMode.Items.AddRange(["TCP · Entwicklerendpunkt","USB · Android Accessory"]);transportMode.SelectedIndex=0;
        var listUsb=MainWindow.Button(I18n.Get("Charge USB devices …", "cc01709e1946"));
        var pickRuntime=MainWindow.Button(I18n.Get("Select DLL …", "4690ac5409d2"));
        pickRuntime.Click+=(_,_)=>{
            using var picker=new OpenFileDialog{Title=I18n.Get("Existing USB runtime", "0e139e95312e"),Filter="libusb-1.0.dll|libusb-1.0.dll",CheckFileExists=true};
            if(picker.ShowDialog(this)==DialogResult.OK){usbLibrary.Text=picker.FileName;usbDevices.Items.Clear();}
        };
        var runtimeRow=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=2,AutoSize=true};
        runtimeRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));runtimeRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        runtimeRow.Controls.Add(usbLibrary,0,0);runtimeRow.Controls.Add(pickRuntime,1,0);
        listUsb.Click+=async(_,_)=>{
            if(LocalSessionGuard.Covered||LocalUsers.Locked)return;
            listUsb.Enabled=pickRuntime.Enabled=false;
            try
            {
                var devices=await engine.ReadAndroidAutoUsb(new(usbLibrary.TextLength==0?null:usbLibrary.Text,true),lifetime.Token);
                if(IsDisposed)return;
                usbDevices.Items.Clear();usbDevices.Items.AddRange(devices.Select(device=>new UsbChoice(device)).Cast<object>().ToArray());
                if(devices.Length==1)usbDevices.SelectedIndex=0;
                switchAccessory.Checked=false;status.Text=devices.Length==0?
                    I18n.Get("Not a suitable USB device visible. Check phone and existing USB runtime.", "482b68f9ae76"):devices.Length+(" " + I18n.Get("suitable USB devices visible.", "f6a6e1634adb"));
            }
            catch(OperationCanceledException){}
            catch(Exception error)when(error is not OutOfMemoryException){if(!IsDisposed)status.Text=I18n.Display(error.Message);}
            finally{if(!IsDisposed)listUsb.Enabled=pickRuntime.Enabled=transportMode.SelectedIndex==1;}
        };
        void Mode()
        {
            bool usb=transportMode.SelectedIndex==1;
            adapter.Enabled=peer.Enabled=port.Enabled=refresh.Enabled=!usb;
            usbDevices.Enabled=usbLibrary.Enabled=pickRuntime.Enabled=listUsb.Enabled=usb;
            switchAccessory.Enabled=usb&&usbDevices.SelectedItem is UsbChoice {Device.CanSwitch:true};
            if(!switchAccessory.Enabled)switchAccessory.Checked=false;
        }
        transportMode.SelectedIndexChanged+=(_,_)=>Mode();
        usbDevices.SelectedIndexChanged+=(_,_)=>{switchAccessory.Checked=false;switchAccessory.Enabled=transportMode.SelectedIndex==1&&usbDevices.SelectedItem is UsbChoice {Device.CanSwitch:true};};
        Mode();
        maximum.Enabled=false;record.CheckedChanged+=(_,_)=>maximum.Enabled=record.Checked;
        Row(0,I18n.Get("Connection", "036781f17340"),transportMode);
        Row(1,"Adapter",adapter);Row(2,I18n.Get("Telephone (IP address)", "52e6be70c756"),peer);Row(3,"Entwicklerport",Bar(port,refresh));
        Row(4,I18n.Get("USB runtime", "c07b743f50b8"),runtimeRow);Row(5,I18n.Get("USB device", "053340f32694"),Bar(usbDevices,listUsb,switchAccessory));
        Row(6,I18n.Get("Own device identity", "13b7a9066e35"),files);Row(7,I18n.Get("PFX password", "107d1a653d43"),password);Row(8,"Telefonzertifikat · SHA-256",fingerprint);
        Row(9,I18n.Get("Consignee name", "a1d2b1a9fe3c"),name);
        Row(10,I18n.Get("Display", "2e2f6d648fdd"),Bar(resolution,fps,new Label{Text="fps · DPI",AutoSize=true},dpi,new Label{Text=I18n.Get("Minutes", "135cc4d303fb"),AutoSize=true},minutes));
        Row(11,I18n.Get("Media and operation", "f9a90438fdea"),Bar(audio,input,night,stationary));
        Row(12,I18n.Get("Compatibility", "54b53e1044cd"),Bar(autoChannels,encryptedAuth));
        Row(13,"Telefoninformationen",Bar(mediaInfo,navigationInfo,modernNavigation,phoneInfo));
        navigationInfo.CheckedChanged+=(_,_)=>{modernNavigation.Enabled=navigationInfo.Checked;if(!navigationInfo.Checked)modernNavigation.Checked=false;};
        var listMics=MainWindow.Button(I18n.Get("Charging microphones …", "36a06dd85b7a"));
        micEnabled.CheckedChanged+=(_,_)=>microphones.Enabled=micEnabled.Checked&&listMics.Enabled;
        listMics.Click+=async(_,_)=>{
            if(LocalSessionGuard.Covered||LocalUsers.Locked)return;
            listMics.Enabled=microphones.Enabled=false;
            try
            {
                var devices=await engine.ReadCarlinkMicrophones(new(true),lifetime.Token);
                if(IsDisposed)return;
                string? previous=(microphones.SelectedItem as MicChoice)?.Device.Id;
                microphones.Items.Clear();microphones.Items.AddRange(devices.Select(device=>new MicChoice(device)).Cast<object>().ToArray());
                if(devices.Length==1)microphones.SelectedIndex=0;
                else for(int i=0;i<devices.Length;i++)if(devices[i].Id==previous)microphones.SelectedIndex=i;
                status.Text=devices.Length==0?I18n.Get("No local recording equipment found.", "05769befbd5c"):devices.Length+(" " + I18n.Get("Recording equipment available.", "56b5d78b53fb"));
            }
            catch(OperationCanceledException){}
            catch(Exception error)when(error is not OutOfMemoryException){if(!IsDisposed)status.Text=I18n.Display(error.Message);}
            finally{if(!IsDisposed){listMics.Enabled=true;microphones.Enabled=micEnabled.Checked;}}
        };
        Row(14,I18n.Get("Microphone", "303d5cc736fb"),Bar(micEnabled,microphones,listMics));
        var start=MainWindow.Button(I18n.Get("Opening projection …", "1b2f4cc67e66"),true);start.Click+=(_,_)=>Start();
        var close=MainWindow.Button(I18n.Get("Close", "b808f6e97075"));close.DialogResult=DialogResult.Cancel;
        Row(15,I18n.Get("Recording", "57b7a97b5795"),Bar(record,maximum,new Label{Text="MiB",AutoSize=true},start,close));
        status.Text=I18n.Get("Select the USB phone or TCP developer endpoint set up and its confirmed certificate identity.", "2da6febf5fd3");
        layout.Controls.Add(status,0,16);layout.SetColumnSpan(status,2);Controls.Add(layout);CancelButton=close;
        RefreshAdapters(endpoint);
        if(endpoint!=null)peer.Text=endpoint.Peer;
        FormClosed+=(_,_)=>{lifetime.Cancel();lifetime.Dispose();};
    }
    private void RefreshAdapters(WindowsDirectEndpoint? endpoint=null)
    {
        var previous=(adapter.SelectedItem as AdapterChoice)?.Value;
        adapter.Items.Clear();foreach(var item in Engine.DeviceLinkAdapters())adapter.Items.Add(new AdapterChoice(item));
        if(adapter.Items.Count==0)return;
        string? id=endpoint?.AdapterId??previous?.Id,address=endpoint?.Adapter??previous?.Address;
        int selected=adapter.Items.Cast<AdapterChoice>().ToList().FindIndex(item=>item.Value.Id==id&&item.Value.Address==address);
        adapter.SelectedIndex=Math.Max(0,selected);
    }
    private void Start()
    {
        if(LocalSessionGuard.Covered||LocalUsers.Locked)return;
        try
        {
            bool usb=transportMode.SelectedIndex==1;
            var choice=adapter.SelectedItem as AdapterChoice;
            var selectedUsb=usb?(usbDevices.SelectedItem as UsbChoice)?.Device:null;
            if(!usb&&choice==null)throw new FormatException(I18n.Get("Select a local adapter.", "acd80439d2b0"));
            if(usb&&selectedUsb==null)throw new FormatException(I18n.Get("Select the exact Android USB device.", "f5198a051332"));
            string? capture=null;
            if(record.Checked)
            {
                using var save=new SaveFileDialog{Title=I18n.Get("Taking Android Auto", "4412b694bdb5"),Filter="Matroska|*.mkv",DefaultExt="mkv",
                    FileName="Android-Auto-"+DateTime.Now.ToString("yyyy-MM-dd-HH-mm")+".mkv",AddExtension=true,OverwritePrompt=false};
                if(save.ShowDialog(this)!=DialogResult.OK)return;
                capture=save.FileName;
            }
            var (width,height)=resolution.SelectedIndex switch{0=>(800,480),2=>(1920,1080),_=>(1280,720)};
            var request=new AndroidAutoRequest(usb?"":choice!.Value.Address,usb?"":peer.Text,certificate.Text,fingerprint.Text,name.Text,(int)port.Value,
                width,height,fps.SelectedIndex==1?60:30,(int)dpi.Value,(int)minutes.Value,audio.Checked,input.Checked,night.Checked,
                stationary.Checked,autoChannels.Checked,encryptedAuth.Checked,usb?null:choice!.Value.Id,capture,(long)maximum.Value*1024*1024,
                CertificatePassword:password.TextLength==0?null:password.Text,
                MicrophoneDevice:micEnabled.Checked?(microphones.SelectedItem as MicChoice)?.Device.Id??
                    throw new FormatException(I18n.Get("Select a local microphone.", "b83626debaab")):null,
                UsbDevice:selectedUsb?.Id,LibUsbPath:usb&&usbLibrary.TextLength>0?usbLibrary.Text:null,SwitchAccessory:usb&&switchAccessory.Checked,
                MediaStatus:mediaInfo.Checked,NavigationStatus:navigationInfo.Checked,PhoneStatus:phoneInfo.Checked,ModernNavigation:modernNavigation.Checked);
            var review=engine.PreviewAndroidAuto(request);
            ShowReviewed(this,engine,new(Storage.Root,request with{Revision=review.Revision,Confirm=true}));
            status.Text=Describe(engine.AndroidAutoCurrent());
        }
        catch(Exception error)when(error is not OutOfMemoryException){status.Text=I18n.Display(error.Message);}
        finally{password.Clear();}
    }
    internal static string Describe(AndroidAutoStatus current)
    {
        string message=current.Issue??(current.State switch
        {
            "connecting"=>I18n.Get("Connection is established …", "402a95217f0e"),"negotiating"=>I18n.Get("Device identity is checked …", "3afc25b76359"),
            "waiting-discovery" or "discovering"=>I18n.Get("Services are agreed upon …", "46ccad1823a6"),
            "waiting-video"=>I18n.Get("Wait for the projection image …", "ef0d7e73fcde"),
            "streaming"=>$"{current.Phone??"Android Auto"} · {current.Width} × {current.Height} · {current.Frames:N0} Images · {current.AudioPackets:N0} Audiopakete · {current.Gaps:N0} Gaps",
            "ended"=>I18n.Get("Android Auto projection is finished.", "95c5252b5eb9"),_=>I18n.Get("Ready.", "3fd371040d28")
        });
        if(current.Protocol!=null)message+=" · "+current.Protocol;
        message+=" · "+(current.Transport=="usb"?"USB":"TCP");
        if(current.Encrypted)message+=" · TLS";
        if(current.Microphone is {} mic)message+=(" " + I18n.Get("· microphone", "a96c3d3f381a") + " ")+(mic.Issue??(!mic.Enabled?"stumm":mic.Capturing?
            mic.Packets+(" " + I18n.Get("Packages ·", "a47711917185") + " ")+mic.Dropped+" verworfen":mic.Requested?I18n.Get("is opened", "2f95b5f2aadc"):"bereit"));
        if(current.Recording!=null)message+=" · "+MiracastWindow.DescribeRecording(current.Recording);
        if(current.MediaInfo!=null)message+=(" " + I18n.Get("· Media status", "163700a86e2f"));
        if(current.Navigation!=null)message+=" · Navigation";
        if(current.Calls!=null)message+=(" " + I18n.Get("· Telephone status", "3b903b429a93"));
        return message;
    }
    internal static void ShowReviewed(Form owner,Engine engine,AndroidAutoLaunch launch)
    {
        if(LocalSessionGuard.Covered||LocalUsers.Locked||Storage.Root!=launch.Root)return;
        var review=engine.PreviewAndroidAuto(launch.Request);
        if(!launch.Request.Confirm||review.Revision!=launch.Request.Revision)throw new IOException(I18n.Get("The verified Android Auto connection has changed.", "90840a425ba1"));
        string endpoint=review.Transport=="usb"?review.Peer:review.Peer+":"+review.Port;
        string message=$"Android Auto from {endpoint} Opening?\n{review.Width} × {review.Height} · {review.Fps} fps\nTelefonzertifikat: {review.PeerFingerprint}\nOwn identity: {review.ClientSubject}";
        if(review.UsbDevice is {} usb)
        {
            message+=$"\nUSB {usb.Vendor:X4}:{usb.Product:X4} {I18n.Get("· Physical connection", "bbf3e5aaedb1")} {usb.Bus}-{usb.PortPath}";
            if(!usb.Accessory)message+=("\n" + I18n.Get("The selected phone may log in to the accessory mode once again.", "e788568b0c39"));
        }
        if(review.Input)message+=("\n" + I18n.Get("Release the phone's touch and media control.", "372ceca16d4f"));
        if(review.MediaStatus)message+=("\n" + I18n.Get("Music title, artist, album and cover received.", "1df99a1f22c0"));
        if(review.NavigationStatus)message+=("\n" + I18n.Get("Receive navigational instructions and current destinations for the current session.", "c639991ca1a9"));
        if(review.PhoneStatus)message+=("\n" + I18n.Get("Receive call statuses and signal strength for the current session.", "20712ae53159"));
        if(review.MicrophoneName!=null)message+=("\n" + I18n.Get("Microphone:", "10bb9827e650") + " ")+review.MicrophoneName+(" " + I18n.Get("· only on request from the connected phone. local recording does not include a microphone return channel.", "c4ecc71d7a59"));
        if(review.RecordingPath!=null)message+=("\n" + I18n.Get("Inclusion in", "7ba100365741") + " ")+review.RecordingPath;
        if(MessageBox.Show(owner,message,"Android Auto",MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
        using var preview=new TheaterPlayerPreview("Android Auto",(sink,token)=>engine.PlayReviewedAndroidAuto(launch,sink,token),
            lowLatency:true,telemetry:()=>Describe(engine.AndroidAutoCurrent()),startupSeconds:210);
        AndroidAutoInputWindow? controller=null;
        AndroidAutoStatusWindow? details=null;
        if(review.MediaStatus||review.NavigationStatus||review.PhoneStatus)preview.AddToolButton("Telefoninformationen",I18n.Get("Show media, navigation and call status", "c7ad55267538"),()=>
        {
            if(details is {IsDisposed:false}){details.Activate();return;}
            var current=engine.AndroidAutoCurrent();
            if(current.Id==null)return;
            details=new AndroidAutoStatusWindow(engine,current.Id,review.MediaStatus,review.NavigationStatus,review.PhoneStatus);
            details.Show(preview);
        });
        if(review.MicrophoneName!=null)preview.AddToolButton(I18n.Get("Microphone", "303d5cc736fb"),I18n.Get("Mute or share Android car microphone", "78f1644b0e4d"),()=>
        {
            var current=engine.AndroidAutoCurrent();
            if(current.Id==null||current.Microphone==null)return;
            bool enable=!current.Microphone.Enabled;
            if(enable&&MessageBox.Show(preview,"Releasing the selected microphone for the phone?","Android Auto",
                MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
            _=ToggleMicrophone(engine,current.Id,enable,preview);
        });
        if(review.Input)preview.AddToolButton(I18n.Get("Remote control", "5bca6448743e"),I18n.Get("Control Android Auto by Touch and Media Keys", "d6f66980b3db"),()=>
        {
            if(controller is {IsDisposed:false}){controller.Activate();return;}
            var view=engine.AndroidAutoCurrent();
            if(view.Id==null||!view.InputReady){MessageBox.Show(preview,I18n.Get("Wait for the released input channel.", "5cfdac885d3d"),"Android Auto");return;}
            controller=new AndroidAutoInputWindow(engine,view.Id,review.Night);controller.Show(preview);
        });
        try{preview.ShowDialog(owner);}finally{controller?.Dispose();details?.Dispose();}
    }
    private static async Task ToggleMicrophone(Engine engine,string id,bool enabled,Form owner)
    {
        try
        {
            if(!await engine.AndroidAutoInput(new(id,"microphone",Enabled:enabled,Confirm:true),CancellationToken.None)&&!owner.IsDisposed)
                MessageBox.Show(owner,I18n.Get("Microphone is not available in this session.", "ec86d19b1949"),"Android Auto");
        }
        catch(Exception error)when(error is not OutOfMemoryException){if(!owner.IsDisposed)MessageBox.Show(owner,error.Message,"Android Auto");}
    }
}
