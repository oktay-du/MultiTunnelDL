using MultiTunnelDL.Core;

internal sealed class KdeConnectWindow:Form
{
    private sealed record AdapterChoice(LocalLinkAdapter Adapter)
    {public override string ToString()=>Adapter.Name+" · "+Adapter.Address;}
    private readonly Engine engine;
    private readonly List<string> items=[],paths=[];
    private readonly ComboBox adapters=new(){DropDownStyle=ComboBoxStyle.DropDownList,Width=360,AccessibleName="KDE Connect-Netzwerkadapter"};
    private readonly TextBox peer=new(){Width=160,PlaceholderText=I18n.Get("Device IP", "2f7a6e8e721c"),AccessibleName=I18n.Get("KDE Connect counterpart", "ab2aa18ae95c")};
    private readonly TextBox remoteId=new(){Dock=DockStyle.Fill,PlaceholderText=I18n.Get("Optional device ID", "cd23ee31adca"),AccessibleName=I18n.Get("Removed KDE Connect Device ID", "e6e7dc32d7d9")};
    private readonly TextBox name=new(){Width=180,Text="MultiTunnelDL",MaxLength=32,AccessibleName=I18n.Get("Own device name", "dac1716101db")};
    private readonly NumericUpDown port=new(){Minimum=1716,Maximum=1764,Value=1716,Width=75,AccessibleName=I18n.Get("Direct KDE Connect port", "2a05f94183af")};
    private readonly CheckBox direct=new(){Text=I18n.Get("Directly connected", "818c21fd6afe"),AutoSize=true};
    private readonly ComboBox protocol=new(){DropDownStyle=ComboBoxStyle.DropDownList,Width=115,AccessibleName="KDE Connect-Protokollversion"};
    private readonly CheckBox clipboardShare=new(){Text=I18n.Get("Clipboard", "99a88a344519"),AutoSize=true,Checked=true};
    private readonly CheckBox remoteMedia=new(){Text=I18n.Get("Player of the counterpart", "2a39adf252fc"),AutoSize=true,Checked=true};
    private readonly CheckBox sharePlayer=new(){Text=I18n.Get("Let your own player be controlled", "88cc338f5b13"),AutoSize=true};
    private readonly CheckBox shareDetails=new(){Text=I18n.Get("Share the title and interpreter", "b789bd6aaf55"),AutoSize=true};
    private readonly CheckBox shareBattery=new(){Text=I18n.Get("Sharing your own battery", "4bdfcc1882ba"),AutoSize=true};
    private readonly CheckBox findDevice=new(){Text=I18n.Get("Letting the bell ring here", "01861a6e707c"),AutoSize=true};
    private readonly CheckBox receiveNotifications=new(){Text=I18n.Get("Receiving device notifications", "9e21be7524c8"),AutoSize=true};
    private readonly CheckBox shareNotifications=new(){Text=I18n.Get("Offer your own app hints", "54afac290d1e"),AutoSize=true};
    private readonly CheckBox remoteInput=new(){Text=I18n.Get("Use the opposite station by mouse and keyboard", "6ab357086676"),AutoSize=true};
    private readonly CheckBox receiveInput=new(){Text=I18n.Get("Service multitunnelDL from opposite station", "269c4177b2b7"),AutoSize=true};
    private readonly CheckBox remoteCommands=new(){Text=I18n.Get("Retrieve device commands", "3047d1b3d463"),AutoSize=true};
    private readonly CheckBox shareCommands=new(){Text=I18n.Get("Offer download commands", "90ce8b655a37"),AutoSize=true,
        AccessibleDescription=I18n.Get("Provides queue functions. Each action requires its own acceptance.", "6e94e6f8d7e1")};
    private readonly CheckBox remoteVolume=new(){Text=I18n.Get("Controlling equipment volume", "5e58af2699f4"),AutoSize=true};
    private readonly CheckBox shareSystemVolume=new(){Text=I18n.Get("Offering Windows Audio Outputs", "4392271bf88c"),AutoSize=true,
        AccessibleDescription=I18n.Get("Each change in volume must be confirmed individually.", "010183cd580d")};
    private readonly CheckBox receiveCalls=new(){Text=I18n.Get("Receiving call events", "783a50f08966"),AutoSize=true};
    private readonly CheckBox pauseOnCall=new(){Text=I18n.Get("Pause your own player on a call", "dfc343c76627"),AutoSize=true};
    private readonly CheckBox remotePresenter=new(){Text=I18n.Get("Send presentation pointers", "dcb0364744d7"),AutoSize=true};
    private readonly CheckBox receivePresenter=new(){Text=I18n.Get("Receive presentation pointers in media windows", "563e2e66c105"),AutoSize=true};
    private readonly CheckBox shareSftp=new(){Text=I18n.Get("Sharing selected files on request", "5ecfcf7cd13f"),AutoSize=true};
    private readonly CheckBox remoteSftp=new(){Text=I18n.Get("Search files on the device", "3060ab6c024f"),AutoSize=true};
    private readonly CheckBox receiveConnectivity=new(){Text=I18n.Get("Display mobile radio signal", "171503715c62"),AutoSize=true};
    private readonly TextBox directory=new(){Dock=DockStyle.Fill,ReadOnly=true,AccessibleName=I18n.Get("KDE Connect Receiving Folder", "a59219f67ddd")};
    private readonly NumericUpDown minutes=new(){Minimum=1,Maximum=120,Value=15,Width=70,AccessibleName=I18n.Get("Connection time in minutes", "4573da06f42f")};
    private readonly NumericUpDown maximum=new(){Minimum=1,Maximum=1048576,Value=1024,Width=100,AccessibleName=I18n.Get("Maximum file size in MiB", "80e962dd9cb8")};
    private readonly TextBox fingerprint=new(){Dock=DockStyle.Fill,ReadOnly=true,AccessibleName="KDE Connect-Zertifikatsfingerabdruck"};
    private readonly TextBox code=new(){Width=160,ReadOnly=true,AccessibleName="KDE Connect-Kopplungscode"};
    private readonly TextBox message=new(){Dock=DockStyle.Fill,ReadOnly=true,Multiline=true,ScrollBars=ScrollBars.Vertical,AccessibleName=I18n.Get("KDE Connect offering", "75c1de231594")};
    private readonly TextBox received=new(){Dock=DockStyle.Fill,ReadOnly=true,Multiline=true,ScrollBars=ScrollBars.Vertical,AccessibleName=I18n.Get("Received text or link", "369a5779569a")};
    private readonly Label status=new(){Dock=DockStyle.Fill,UseMnemonic=false,AccessibleName=I18n.Get("KDE Connect connection status", "82e27ede4d71")};
    private readonly ProgressBar progress=new(){Dock=DockStyle.Fill,Maximum=1000,AccessibleName=I18n.Get("KDE Connect transmission", "438e14831c3c")};
    private readonly ListBox files=new(){Dock=DockStyle.Fill,SelectionMode=SelectionMode.MultiExtended,AccessibleName=I18n.Get("Files for KDE Connect", "31ee444d6b04")};
    private readonly Button start=MainWindow.Button(I18n.Get("Connect …", "9d91c6cb3193"),true),stop=MainWindow.Button(I18n.Get("Disconnect", "6a5ca09ccfe0")),
        pair=MainWindow.Button(I18n.Get("Coupling", "3602ea9bed55")),verify=MainWindow.Button(I18n.Get("Code confirming …", "3fb149079c16"),true),deny=MainWindow.Button(I18n.Get("Rejecting the link", "46a5912e7df5")),
        unpair=MainWindow.Button(I18n.Get("Detach coupling", "a9c3b2e7a187")),accept=MainWindow.Button(I18n.Get("Assuming …", "4cf9a2578e11"),true),reject=MainWindow.Button(I18n.Get("Decline", "7be75ced7162")),
        send=MainWindow.Button(I18n.Get("Send files …", "c1a4f33f4ca3"),true),sendText=MainWindow.Button("Text …"),sendLink=MainWindow.Button("Link …"),
        ping=MainWindow.Button("Ping"),battery=MainWindow.Button(I18n.Get("Ask for the battery", "5e6de34ba8f3")),
        clipboard=MainWindow.Button(I18n.Get("Send the clipboard …", "1f2fed107c45")),media=MainWindow.Button("Player …"),ring=MainWindow.Button(I18n.Get("Device ringing …", "be3871152c9b")),
        notifications=MainWindow.Button(I18n.Get("Notifications …", "1f8a14b10d8a")),input=MainWindow.Button(I18n.Get("Remote control …", "141095fbf077")),commands=MainWindow.Button(I18n.Get("Equipment commands …", "4284248dab02")),
        volume=MainWindow.Button(I18n.Get("Volume …", "011c288ac50b")),calls=MainWindow.Button(I18n.Get("Calls …", "db929f85b07f")),connectivity=MainWindow.Button(I18n.Get("Mobile phone queries", "bae0870e0dc4")),sftp=MainWindow.Button(I18n.Get("Device files …", "8b8a16cfa62b")),sftpShare=MainWindow.Button("Dateifreigabe …"),presenter=MainWindow.Button(I18n.Get("Presentation pointer …", "549641c6a871"));
    private readonly CancellationTokenSource lifetime=new();
    private readonly System.Windows.Forms.Timer timer=new(){Interval=300};
    private bool busy,transferring;
    private string? displayedOffer,displayedReceive;
    private DateTimeOffset? sounded;
    internal KdeConnectWindow(Engine engine,IEnumerable<string>? selected=null,WindowsDirectEndpoint? endpoint=null,PrivateMediaDiscovered? discovered=null)
    {
        this.engine=engine;items.AddRange((selected??[]).Take(32));ServicesWindow.Style(this,"KDE Connect",new Size(1060,755));
        MinimumSize=new Size(740,570);FormBorderStyle=FormBorderStyle.Sizable;
        var root=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=1,RowCount=4,Padding=new Padding(10)};
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));root.RowStyles.Add(new RowStyle(SizeType.Percent,60));
        root.RowStyles.Add(new RowStyle(SizeType.Percent,40));root.RowStyles.Add(new RowStyle(SizeType.AutoSize));Controls.Add(root);
        var setup=new TableLayoutPanel{Dock=DockStyle.Top,AutoSize=true,ColumnCount=2,RowCount=8};
        setup.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,165));setup.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
        void Row(int y,string title,Control value)
        {setup.Controls.Add(new Label{Text=title,AutoSize=true,Anchor=AnchorStyles.Left},0,y);setup.Controls.Add(value,1,y);}
        Row(0,"Adapter",Bar(adapters,Button(I18n.Get("Refresh", "96bf0098166f"),Adapters)));
        protocol.Items.AddRange(["Version 8","Version 7"]);protocol.SelectedIndex=0;
        Row(1,I18n.Get("Peer", "6d1e0765218a"),Bar(peer,direct,port,name,protocol));Row(2,I18n.Get("Device ID", "bbf2892ac55e"),remoteId);
        var output=new TableLayoutPanel{Dock=DockStyle.Fill,AutoSize=true,ColumnCount=2};
        output.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));output.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        output.Controls.Add(directory,0,0);output.Controls.Add(Button(I18n.Get("Folder …", "779b440cbf2e"),ChooseDirectory),1,0);
        Row(3,I18n.Get("Receiving folders", "9840d0dec9d2"),output);
        Row(4,I18n.Get("Connection", "036781f17340"),Bar(minutes,new Label{Text=I18n.Get("Minutes", "135cc4d303fb"),AutoSize=true},maximum,new Label{Text=I18n.Get("MiB per file", "7c41e0160f06"),AutoSize=true},start,stop));
        Row(5,I18n.Get("Certificate", "3f52607cd402"),fingerprint);Row(6,I18n.Get("Coupling", "ad531354d43b"),Bar(code,pair,verify,deny,unpair));
        var featureTabs=new TabControl{Dock=DockStyle.Fill,Height=116,AccessibleName=I18n.Get("Optional KDE Connect functions", "bdbe5e5abfb6")};
        void Features(string title,params Control[] options)
        {
            var page=new TabPage(title);
            var panel=new FlowLayoutPanel{Dock=DockStyle.Fill,AutoScroll=true,WrapContents=true,Padding=new Padding(6)};
            panel.Controls.AddRange(options);page.Controls.Add(panel);featureTabs.TabPages.Add(page);
        }
        Features(I18n.Get("Exchange of information", "063834abe00c"),clipboardShare,receiveNotifications,shareNotifications,remoteCommands,shareCommands,remoteSftp,shareSftp);
        Features(I18n.Get("Media and operation", "f9a90438fdea"),remoteMedia,sharePlayer,shareDetails,remoteVolume,shareSystemVolume,remoteInput,receiveInput,remotePresenter,receivePresenter);
        Features(I18n.Get("Device status", "d0b620901e56"),shareBattery,findDevice,receiveCalls,pauseOnCall,receiveConnectivity);
        Row(7,I18n.Get("Device functions", "2b02f825b21f"),featureTabs);
        root.Controls.Add(setup,0,0);
        var middle=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=2,RowCount=1};
        middle.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,50));middle.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,50));
        var sendGroup=new GroupBox{Text=I18n.Get("Send", "079bef4e232f"),Dock=DockStyle.Fill};var receiveGroup=new GroupBox{Text=I18n.Get("Offer received", "b80a634cc7c2"),Dock=DockStyle.Fill};
        var sendBar=Bar(Button(I18n.Get("Files …", "694a22f7c5b8"),ChooseFiles),Button(I18n.Get("Remove selected", "6cf3c2bfc54c"),Remove),send,sendText,sendLink,clipboard);sendBar.Dock=DockStyle.Bottom;
        sendGroup.Controls.Add(files);sendGroup.Controls.Add(sendBar);
        var receiveBar=Bar(accept,reject);receiveBar.Dock=DockStyle.Bottom;
        receiveGroup.Controls.Add(message);receiveGroup.Controls.Add(receiveBar);middle.Controls.Add(sendGroup,0,0);middle.Controls.Add(receiveGroup,1,0);
        root.Controls.Add(middle,0,1);
        var last=new GroupBox{Text=I18n.Get("Received text or link", "369a5779569a"),Dock=DockStyle.Fill};
        var lastBar=Bar(Button(I18n.Get("Copy", "472050b730a6"),()=>{if(received.Text.Length>0)Clipboard.SetText(received.Text);}),ping,battery,media,ring,notifications,input,commands,volume,calls,connectivity,sftp,sftpShare,presenter,
            Button(I18n.Get("Equipment …", "2cef2fe9ab23"),Peers),Button(I18n.Get("History …", "5fb2f7b7bbf3"),History));lastBar.Dock=DockStyle.Bottom;
        last.Controls.Add(received);last.Controls.Add(lastBar);root.Controls.Add(last,0,2);
        var bottom=new TableLayoutPanel{Dock=DockStyle.Bottom,AutoSize=true,ColumnCount=1,RowCount=2};
        bottom.Controls.Add(progress,0,0);bottom.Controls.Add(status,0,1);status.Height=48;root.Controls.Add(bottom,0,3);
        directory.Text=Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        direct.CheckedChanged+=(_,_)=>port.Enabled=direct.Checked;port.Enabled=false;
        protocol.SelectedIndexChanged+=(_,_)=>{
            if(protocol.SelectedIndex==1)direct.Checked=false;
            direct.Enabled=protocol.SelectedIndex==0;
        };
        start.Click+=async(_,_)=>await Run(Start);
        stop.Click+=async(_,_)=>await Run(async()=>
        {var current=engine.KdeCurrent();if(current.Id!=null && Confirm(I18n.Get("Disconnect KDE Connect?", "bfa5fdad3d56")))await engine.StopKde(new(current.Id,true),lifetime.Token);});
        pair.Click+=async(_,_)=>await Run(async()=>{if(Confirm(I18n.Get("Request KDE Connect coupling?", "153e530f203d")))await engine.PairKde(new(CurrentId(),Confirm:true),lifetime.Token);});
        verify.Click+=async(_,_)=>await Run(async()=>
        {
            var view=engine.KdeCurrent();
            if(view.PairCode==null)return;
            if(view.ProtocolVersion==7)
            {
                if(!Confirm(I18n.Get("With KDE Connect 7, the certificate's SHA-256 fingerprint must be found directly on the opposite side of the document.", "56f2bf4ef564")))return;
                if(DeviceSharingWindow.AskText(this,I18n.Get("Enter SHA-256 of the device certificate", "35827ae12806")) is {} fingerprintText)
                    await engine.ConfirmKdePair(new(CurrentId(),fingerprintText.Trim(),true),lifetime.Token);
            }
            else if(Confirm((I18n.Get("If the code is used on both devices", "8dbd5ad5b09b") + " ")+view.PairCode+(" " + I18n.Get("Displayed?", "6a1625407e15"))))
                await engine.ConfirmKdePair(new(CurrentId(),view.PairCode,true),lifetime.Token);
        });
        deny.Click+=async(_,_)=>await Run(async()=>{if(Confirm(I18n.Get("Rejecting coupling?", "c1e55157bab7")))await engine.ConfirmKdePair(new(CurrentId(),Confirm:true,Accept:false),lifetime.Token);});
        unpair.Click+=async(_,_)=>await Run(async()=>{if(Confirm(I18n.Get("Canceled stored coupling?", "9886daca8ed3")))await engine.UnpairKde(new(CurrentId(),true),lifetime.Token);});
        accept.Click+=(_,_)=>Approve(true);reject.Click+=(_,_)=>Approve(false);
        send.Click+=async(_,_)=>await Share(new(CurrentId(),items.ToArray(),paths.ToArray()));
        sendText.Click+=async(_,_)=>{var text=DeviceSharingWindow.AskText(this,"KDE Connect-Text");if(text!=null)await Share(new(CurrentId(),Text:text));};
        sendLink.Click+=async(_,_)=>{var url=DeviceSharingWindow.AskText(this,"KDE Connect-Link");if(url!=null)await Share(new(CurrentId(),Link:url));};
        ping.Click+=async(_,_)=>await Run(async()=>{if(Confirm(I18n.Get("Send ping to the coupled device?", "4702c1174eba")))await engine.PingKde(new(CurrentId(),Confirm:true),lifetime.Token);});
        battery.Click+=async(_,_)=>await Run(async()=>{if(Confirm(I18n.Get("Retrieve battery status of the coupled device?", "c537cba4539d")))await engine.PingKde(new(CurrentId(),true,true),lifetime.Token);});
        clipboard.Click+=async(_,_)=>await Run(SendClipboard);
        media.Click+=(_,_)=>Safe(()=>{using var window=new KdeRemoteMediaWindow(engine,CurrentId());window.ShowDialog(this);});
        ring.Click+=async(_,_)=>await Run(async()=>{if(Confirm(I18n.Get("Make the coupled device ring?", "83cf70c41a20")))await engine.FindKdeDevice(new(CurrentId(),true),lifetime.Token);});
        notifications.Click+=(_,_)=>Safe(()=>{using var dialog=new KdeNotificationWindow(engine,CurrentId());dialog.ShowDialog(this);});
        commands.Click+=(_,_)=>Safe(()=>{
            if(!Confirm(I18n.Get("Show the commands and outputs offered by the coupled counterpart?", "683286c0a32e")))return;
            using var dialog=new KdeCommandWindow(engine,CurrentId());dialog.ShowDialog(this);
        });
        volume.Click+=(_,_)=>Safe(()=>{
            if(!Confirm(I18n.Get("Show audio outputs of the coupled device?", "2dcbeba5ff92")))return;
            using var dialog=new KdeVolumeWindow(engine,CurrentId());dialog.ShowDialog(this);
        });
        calls.Click+=(_,_)=>Safe(()=>{
            if(!Confirm(I18n.Get("Show call events of the paired device?", "5b8f2a118c0c")))return;
            using var dialog=new KdeCallWindow(engine,CurrentId());dialog.ShowDialog(this);
        });
        presenter.Click+=(_,_)=>Safe(()=>{if(!Confirm(I18n.Get("Send presentation pointers to the coupled device?", "5482c149d4be")))return;using var dialog=new KdePresenterWindow(engine,CurrentId());dialog.ShowDialog(this);});
        sftpShare.Click+=async(_,_)=>await Run(async()=>{
            var view=engine.KdeCurrent().SftpShare;
            if(view?.State=="requested"&&view.Request!=null)
            {using var dialog=new KdeSftpShareWindow(engine,CurrentId(),view.Request,items.ToArray(),paths.ToArray());dialog.ShowDialog(this);}
            else if(view?.State=="serving"&&Confirm(I18n.Get("Quit file sharing?", "e164a448b586")))await engine.CloseKdeSftpShare(new(CurrentId(),true),lifetime.Token);
        });
        sftp.Click+=(_,_)=>Safe(()=>{using var dialog=new KdeSftpWindow(engine,CurrentId());dialog.ShowDialog(this);});
        connectivity.Click+=async(_,_)=>await Run(async()=>{
            if(Confirm(I18n.Get("Request a current mobile signal from the coupled remote?", "a8737e19ab4e")))
                await engine.RequestKdeConnectivity(new(CurrentId(),true),lifetime.Token);
        });
        pauseOnCall.Enabled=false;
        receiveCalls.CheckedChanged+=(_,_)=>{if(!receiveCalls.Checked)pauseOnCall.Checked=false;RefreshView();};
        input.Click+=(_,_)=>Safe(()=>{
            if(!Confirm(I18n.Get("Transfer mouse and keyboard input from the remote control window to the coupled device?", "876d6054d057")))return;
            using var dialog=new KdeRemoteInputWindow(engine,CurrentId());dialog.ShowDialog(this);
        });
        sharePlayer.CheckedChanged+=(_,_)=>shareDetails.Enabled=sharePlayer.Checked;shareDetails.Enabled=false;
        Adapters();RenderFiles();
        if(endpoint!=null)
        {
            for(int i=0;i<adapters.Items.Count;i++)
                if(adapters.Items[i] is AdapterChoice choice && choice.Adapter.Address==endpoint.Adapter && choice.Adapter.Id==endpoint.AdapterId)
                {adapters.SelectedIndex=i;break;}
            peer.Text=endpoint.Peer;
        }
        if(discovered!=null)
        {
            remoteId.Text=discovered.DeviceId??"";
            protocol.SelectedIndex=discovered.Mode=="7"?1:0;
            if(protocol.SelectedIndex==0&&discovered.Port is >=1716 and <=1764)
            {direct.Checked=true;port.Value=discovered.Port;}
        }
        timer.Tick+=(_,_)=>RefreshView();timer.Start();RefreshView();
        FormClosed+=(_,_)=>{timer.Stop();timer.Dispose();lifetime.Cancel();lifetime.Dispose();};
    }
    private static FlowLayoutPanel Bar(params Control[] controls)
    {var bar=new FlowLayoutPanel{Dock=DockStyle.Fill,AutoSize=true,WrapContents=true,Padding=new Padding(1)};bar.Controls.AddRange(controls);return bar;}
    private Button Button(string caption,Action command)
    {var button=MainWindow.Button(caption);button.Click+=(_,_)=>Safe(command);return button;}
    private bool Confirm(string question)=>!LocalUsers.Locked && !LocalSessionGuard.Covered &&
        MessageBox.Show(this,question,"KDE Connect",MessageBoxButtons.YesNo,MessageBoxIcon.Question)==DialogResult.Yes;
    private string CurrentId()=>engine.KdeCurrent().Id??"";
    private void Safe(Action action)
    {
        if(LocalUsers.Locked || LocalSessionGuard.Covered)return;
        try{action();}catch(Exception error)when(error is not OutOfMemoryException){MessageBox.Show(this,I18n.Display(error.Message),"KDE Connect");}
    }
    private async Task Run(Func<Task> action)
    {
        if(busy||LocalUsers.Locked||LocalSessionGuard.Covered)return;busy=true;RefreshView();
        try{await action();}
        catch(OperationCanceledException){}
        catch(Exception error)when(error is not OutOfMemoryException){if(!IsDisposed)MessageBox.Show(this,I18n.Display(error.Message),"KDE Connect");}
        finally{busy=false;if(!IsDisposed)RefreshView();}
    }
    private void Adapters()
    {
        var old=(adapters.SelectedItem as AdapterChoice)?.Adapter;
        adapters.Items.Clear();foreach(var adapter in Engine.DeviceLinkAdapters())adapters.Items.Add(new AdapterChoice(adapter));
        if(adapters.Items.Count>0)adapters.SelectedIndex=0;
        if(old!=null)for(int i=0;i<adapters.Items.Count;i++)
            if(adapters.Items[i] is AdapterChoice current && current.Adapter.Id==old.Id && current.Adapter.Address==old.Address)
            {adapters.SelectedIndex=i;break;}
    }
    private void ChooseDirectory()
    {using var dialog=new FolderBrowserDialog{SelectedPath=directory.Text};if(dialog.ShowDialog(this)==DialogResult.OK)directory.Text=dialog.SelectedPath;}
    private void ChooseFiles()
    {
        using var dialog=new OpenFileDialog{Multiselect=true};
        if(dialog.ShowDialog(this)!=DialogResult.OK)return;
        foreach(var path in dialog.FileNames)if(items.Count+paths.Count<32 && !paths.Contains(path,StringComparer.OrdinalIgnoreCase))paths.Add(path);
        RenderFiles();
    }
    private sealed record Selection(string Value,bool Job,string Label){public override string ToString()=>Label;}
    private void RenderFiles()
    {
        files.Items.Clear();var jobs=engine.Snapshot().Jobs;
        foreach(string item in items)files.Items.Add(new Selection(item,true,Path.GetFileName(jobs.FirstOrDefault(job=>job.Id==item)?.File??item)));
        foreach(string path in paths)files.Items.Add(new Selection(path,false,Path.GetFileName(path)));
    }
    private void Remove()
    {
        foreach(var item in files.SelectedItems.Cast<Selection>().ToArray())if(item.Job)items.Remove(item.Value);else paths.Remove(item.Value);
        RenderFiles();
    }
    private async Task Start()
    {
        var adapter=(adapters.SelectedItem as AdapterChoice)?.Adapter??throw new FormatException(I18n.Get("Select a network adapter.", "81f560944505"));
        var request=new KdeConnectRequest(adapter.Address,peer.Text,directory.Text,name.Text,adapter.Id,remoteId.Text,
            direct.Checked?(int)port.Value:0,(int)minutes.Value,(long)maximum.Value*1048576,
            Clipboard:clipboardShare.Checked,RemoteMedia:remoteMedia.Checked,SharePlayer:sharePlayer.Checked,
            SharePlayerDetails:sharePlayer.Checked&&shareDetails.Checked,ShareBattery:shareBattery.Checked,FindDevice:findDevice.Checked,
            ProtocolVersion:protocol.SelectedIndex==1?7:8,ReceiveNotifications:receiveNotifications.Checked,
            ShareNotifications:shareNotifications.Checked,RemoteInput:remoteInput.Checked,ReceiveInput:receiveInput.Checked,
            RemoteCommands:remoteCommands.Checked,ShareCommands:shareCommands.Checked,
            RemoteVolume:remoteVolume.Checked,ShareSystemVolume:shareSystemVolume.Checked,
            ReceiveCalls:receiveCalls.Checked,PausePlayerOnCall:receiveCalls.Checked&&pauseOnCall.Checked,ReceiveConnectivity:receiveConnectivity.Checked,RemoteSftp:remoteSftp.Checked,ShareSftp:shareSftp.Checked,RemotePresenter:remotePresenter.Checked,ReceivePresenter:receivePresenter.Checked);
        var review=engine.PreviewKde(request);
        if(Confirm("KDE Connect "+review.ProtocolVersion+" mit "+review.Peer+(" " + I18n.Get("Connecting?", "f0b57fc52821"))+
            (review.ReceiveNotifications?("\n" + I18n.Get("Notifications of the coupled device can be displayed.", "27ff3bca8678")):"")+
            (review.ShareNotifications?("\n" + I18n.Get("Own multitunnelDL notes can be sent.", "3bcb054885a2")):"")+
            (review.RemoteInput?("\n" + I18n.Get("Entries from the remote control window can be sent to the device.", "2720d169ca75")):"")+
            (review.ReceiveInput?("\n" + I18n.Get("The coupled device can operate the main view and player as long as they are active and unlocked.", "0e62a69d868e")):"")+
            (review.RemoteCommands?("\n" + I18n.Get("Offered device commands can be checked and requested individually.", "87605165fd2f")):"")+
            (review.ShareCommands?("\n" + I18n.Get("The counterpart may request queue functions, and each action is confirmed here individually.", "a4b7d3aad2b2")):"")+
            (review.RemoteVolume?("\n" + I18n.Get("Audio outputs of the counter station can be controlled individually.", "572914803556")):"")+
            (review.ShareSystemVolume?("\n" + I18n.Get("The converse is allowed to see active Windows audio outputs and their volume, and changes must be confirmed individually.", "666eccc91db5")):"")+
            (review.ReceiveCalls?("\n" + I18n.Get("Call events are visible in this coupling.", "ed0a6b3d6341")):"")+
            (review.PausePlayerOnCall?("\n" + I18n.Get("The running MultiTunnelDL player can pause automatically when a call is made.", "1d9aad36261e")):"")+
            (review.ReceiveConnectivity?("\n" + I18n.Get("The counterpart can report its mobile radio signal strengths.", "6e37e0bf0eb0")):"")+
            (review.RemoteSftp?("\n" + I18n.Get("File access can be requested individually.", "a0ba3d1f8ed0")):"")+
            (review.ShareSftp?("\n" + I18n.Get("File releases need the specific file selection.", "8293401ef651")):"")))
            await engine.StartKde(request with{Revision=review.Revision,Confirm=true},lifetime.Token);
    }
    private async Task SendClipboard()
    {
        if(!Clipboard.ContainsText())return;
        using var dialog=new Form();ServicesWindow.Style(dialog,I18n.Get("Send clipboard text", "f024d6a696f6"),new Size(650,360));
        var text=new TextBox{Dock=DockStyle.Fill,Multiline=true,ScrollBars=ScrollBars.Vertical,Text=Clipboard.GetText(),
            AccessibleName=I18n.Get("Check the clipboard text", "7c992df2039e")};
        var send=MainWindow.Button(I18n.Get("Send …", "fcc2a19a906f"),true);send.Dock=DockStyle.Bottom;send.DialogResult=DialogResult.OK;
        dialog.Controls.Add(text);dialog.Controls.Add(send);dialog.AcceptButton=send;
        if(dialog.ShowDialog(this)!=DialogResult.OK)return;
        var request=new KdeClipboardRequest(CurrentId(),text.Text);
        var preview=engine.PreviewKdeClipboard(request);
        if(Confirm(preview.Bytes.ToString("N0")+" Bytes Zwischenablagetext an "+preview.Peer+(" " + I18n.Get("Send?", "47309a3c0ad4"))))
            await engine.SendKdeClipboard(request with{Revision=preview.Revision,Confirm=true},lifetime.Token);
    }
    private async Task Share(KdeConnectShareRequest request)
    {
        if(transferring||LocalUsers.Locked||LocalSessionGuard.Covered)return;
        transferring=true;RefreshView();
        try
        {
            var review=engine.PreviewKdeShare(request);
            if(Confirm((review.Files.Length>0?review.Files.Length+(" " + I18n.Get("Files", "09cce161bf4c")):review.Link!=null?"Link":"Text")+" an "+review.Peer+(" " + I18n.Get("Send?", "47309a3c0ad4"))))
                await engine.SendKde(request with{Revision=review.Revision,Confirm=true},lifetime.Token);
        }
        catch(OperationCanceledException){}
        catch(Exception error)when(error is not OutOfMemoryException){if(!IsDisposed)MessageBox.Show(this,I18n.Display(error.Message),"KDE Connect");}
        finally{transferring=false;if(!IsDisposed)RefreshView();}
    }
    private void Approve(bool yes)=>Safe(()=>
    {
        var view=engine.KdeCurrent();var offer=view.Offer;
        if(view.Id!=null && offer!=null && Confirm(yes?(offer.Kind is "command" or "volume"?
            (I18n.Get("Perform the requested action?", "d78d24cb898f") + "\n")+offer.Name+"\n"+offer.Content:I18n.Get("Accept this KDE Connect offer?", "21fd80ef4e7d")):I18n.Get("Reject this offer?", "12a2aaa50a8e")))
            engine.ApproveKde(new(view.Id,offer.Id,offer.Revision,yes,true));
    });
    internal static string Describe(KdeConnectStatus view)=>view.State switch
    {
        "listening"=>(I18n.Get("Wait for", "dac58e553286") + " ")+view.Peer,"connecting"=>(I18n.Get("Connecting with", "489f77a6e022") + " ")+view.Peer,
        "connected"=>string.Join(" · ",new[]{view.RemoteName,view.Paired?I18n.Get("Coupled", "7a2daeb8ef2c"):I18n.Get("Coupling required", "a71e3456bf7c"),view.Transfer,view.Issue}.Where(x=>!string.IsNullOrEmpty(x))),
        _=>view.Issue??"Ready"
    };
    private void RefreshView()
    {
        if(IsDisposed || LocalUsers.Locked || LocalSessionGuard.Covered)return;
        try
        {
            var view=engine.KdeCurrent();bool active=view.State is "listening" or "connecting" or "connected",connected=view.State=="connected";
            status.Text=Describe(view)+(active?" · Version "+view.ProtocolVersion:"")+(view.Battery.HasValue?(" " + I18n.Get("· battery", "43e4811c7fca") + " ")+view.Battery+" %"+(view.Charging==true?(" " + I18n.Get("Loaded", "9f600087a68a")):""):"")+
                (view.LastPing.HasValue?" · Ping "+view.LastPing.Value.ToLocalTime().ToString("T"):"")+
                (view.SharingPlayer?(" " + I18n.Get("· Released your own player", "8ce3e5c76f95")):"")+
                (view.Connectivity is {} mobile?(" " + I18n.Get("· Mobile telephony", "c387849d55ee") + " ")+(mobile.Signals.Length==0?I18n.Get("No network reported", "110f213b4a97"):
                    string.Join(", ",mobile.Signals.Take(4).Select(signal=>signal.Network+" "+signal.Strength+"/4"))+
                    (mobile.Signals.Length>4?$" +{mobile.Signals.Length-4}":""))+
                    " ("+mobile.Observed.ToLocalTime().ToString("T")+")":"")+
                (view.ReceivesInput?view.InputReady?(" " + I18n.Get("· App remote control ready", "f956c665cfa6")):(" " + I18n.Get("· App remote control waiting for active main view", "1767842707eb")):"");
            fingerprint.Text=view.Fingerprint??"";code.Text=view.ProtocolVersion==7&&view.PairCode!=null?"SHA-256":view.PairCode??"";
            verify.Text=view.ProtocolVersion==7?I18n.Get("Confirming the fingerprint …", "a422d77f0484"):I18n.Get("Code confirming …", "3fb149079c16");
            start.Enabled=!active&&!busy;stop.Enabled=active&&!busy;pair.Enabled=connected&&!view.Paired&&view.PairCode==null&&!busy;
            verify.Enabled=deny.Enabled=connected&&view.PairCode!=null&&!busy;unpair.Enabled=view.Paired&&!busy;
            send.Enabled=sendText.Enabled=sendLink.Enabled=view.Paired&&connected&&!transferring;
            ping.Enabled=battery.Enabled=view.Paired&&connected&&!busy;accept.Enabled=reject.Enabled=view.Offer!=null;
            var capabilities=view.RemoteCapabilities??[];
            clipboard.Enabled=view.Paired&&connected&&!busy&&clipboardShare.Checked&&capabilities.Contains("kdeconnect.clipboard");
            media.Enabled=view.Paired&&connected&&!busy&&remoteMedia.Checked&&capabilities.Contains("kdeconnect.mpris.request");
            ring.Enabled=view.Paired&&connected&&!busy&&capabilities.Contains("kdeconnect.findmyphone.request");
            notifications.Enabled=view.Paired&&connected&&!busy&&(view.ReceivesNotifications||view.SharesNotifications);
            notifications.Text=view.Notifications>0?$"{I18n.Get("Notifications (", "fa80bb5fe24d")}{view.Notifications}) …":I18n.Get("Notifications …", "1f8a14b10d8a");
            input.Enabled=view.Paired&&connected&&!busy&&view.RemoteInput&&capabilities.Contains("kdeconnect.mousepad.request");
            commands.Enabled=view.Paired&&connected&&!busy&&view.RemoteCommands&&capabilities.Contains("kdeconnect.runcommand.request");
            commands.Text=view.RemoteCommandCount>0?$"{I18n.Get("Equipment commands (", "96c57c5fc7e7")}{view.RemoteCommandCount}) …":I18n.Get("Equipment commands …", "4284248dab02");
            volume.Enabled=view.Paired&&connected&&!busy&&view.RemoteVolume&&capabilities.Contains("kdeconnect.systemvolume.request");
            calls.Enabled=view.Paired&&connected&&!busy&&view.ReceivesCalls;
            calls.Text=view.Ringing?I18n.Get("Call ringing …", "5791c507c022"):view.CallCount>0?$"{I18n.Get("Calls (", "47b3b5d6edc2")}{view.CallCount}) …":I18n.Get("Calls …", "db929f85b07f");
            connectivity.Enabled=view.Paired&&connected&&!busy&&view.ReceivesConnectivity&&capabilities.Contains("kdeconnect.connectivity_report.request");
            remotePresenter.Enabled=receivePresenter.Enabled=shareSftp.Enabled=remoteSftp.Enabled=receiveConnectivity.Enabled=!active&&!busy;
            presenter.Enabled=view.Paired&&connected&&!busy&&view.RemotePresenter&&capabilities.Contains("kdeconnect.presenter");
            sftpShare.Enabled=view.Paired&&connected&&!busy&&view.ShareSftp&&view.SftpShare?.State is "requested" or "serving";
            sftpShare.Text=view.SftpShare?.State=="requested"?I18n.Get("File sharing requested!", "763d2a64ce11"):view.SftpShare?.State=="serving"?I18n.Get("End of release …", "6ad203b7640f"):"Dateifreigabe …";
            sftp.Enabled=view.Paired&&connected&&!busy&&view.RemoteSftp&&capabilities.Contains("kdeconnect.sftp.request");
            clipboardShare.Enabled=remoteMedia.Enabled=sharePlayer.Enabled=shareBattery.Enabled=findDevice.Enabled=!active&&!busy;
            receiveNotifications.Enabled=shareNotifications.Enabled=remoteInput.Enabled=receiveInput.Enabled=!active&&!busy;
            remoteCommands.Enabled=shareCommands.Enabled=!active&&!busy;
            remoteVolume.Enabled=shareSystemVolume.Enabled=!active&&!busy;
            receiveCalls.Enabled=!active&&!busy;pauseOnCall.Enabled=receiveCalls.Enabled&&receiveCalls.Checked;
            protocol.Enabled=!active&&!busy;direct.Enabled=protocol.Enabled&&protocol.SelectedIndex==0;port.Enabled=direct.Enabled&&direct.Checked;
            shareDetails.Enabled=sharePlayer.Enabled&&sharePlayer.Checked;
            if(view.RingRequested is {} requested&&requested!=sounded&&DateTimeOffset.UtcNow-requested<TimeSpan.FromSeconds(10))
            {
                sounded=requested;System.Media.SystemSounds.Exclamation.Play();
                status.Text+=(" " + I18n.Get("· Device search", "2d1f2aa526d0"));
                if(WindowState==FormWindowState.Minimized)WindowState=FormWindowState.Normal;
                Activate();
            }
            progress.Value=view.TotalBytes>0?(int)Math.Clamp(view.Bytes*1000d/view.TotalBytes,0,1000):0;
            if(displayedOffer!=view.Offer?.Id)
            {
                displayedOffer=view.Offer?.Id;message.Text=view.Offer is {} offer?
                    offer.Name+(offer.Bytes.HasValue?" · "+offer.Bytes.Value.ToString("N0")+" Bytes":"")+"\r\n"+offer.Content:"";
            }
            var latest=view.LastLink??view.LastText;
            if(displayedReceive!=latest){displayedReceive=latest;received.Text=latest??"";}
        }
        catch(Exception error)when(error is not OutOfMemoryException){status.Text=I18n.Display(error.Message);}
    }
    private void Peers()
    {
        using var window=new Form();ServicesWindow.Style(window,I18n.Get("Coupled KDE Connect devices", "008bef8cfd8c"),new Size(850,400));
        var list=new ListView{Dock=DockStyle.Fill,View=View.Details,FullRowSelect=true,AccessibleName=I18n.Get("Coupled equipment", "2a7a3b654559")};
        list.Columns.Add(I18n.Get("Device", "b32db78620d9"),180);list.Columns.Add("ID",220);list.Columns.Add("Version",70);list.Columns.Add("SHA-256",370);
        void Load()
        {
            list.Items.Clear();foreach(var item in engine.KdePeers())list.Items.Add(new ListViewItem([item.Name,item.Id,item.ProtocolVersion.ToString(),item.Fingerprint]){Tag=item.Id});
        }
        var forget=MainWindow.Button(I18n.Get("Remove coupling", "51f04276d767"));forget.Dock=DockStyle.Bottom;
        forget.Click+=(_,_)=>Safe(()=>{if(list.SelectedItems.Count==1 && Confirm(I18n.Get("Remove this coupling?", "753367193601")))
            {engine.ForgetKde(new((string)list.SelectedItems[0].Tag!,true));Load();}});
        window.Controls.AddRange([list,forget]);Load();window.ShowDialog(this);
    }
    private void History()
    {
        using var window=new Form();ServicesWindow.Style(window,I18n.Get("KDE Connect history", "6f249d593a82"),new Size(750,420));
        var list=new ListView{Dock=DockStyle.Fill,View=View.Details,FullRowSelect=true,AccessibleName=I18n.Get("KDE Connect history", "6f249d593a82")};
        list.Columns.Add(I18n.Get("Time", "74f24931f4dc"),150);list.Columns.Add(I18n.Get("Peer", "6d1e0765218a"),150);list.Columns.Add(I18n.Get("Direction", "73ea47c950ba"),100);list.Columns.Add(I18n.Get("Type", "1b024183cb33"),75);list.Columns.Add("Status",150);
        foreach(var receipt in engine.KdeHistory())list.Items.Add(new ListViewItem([receipt.Finished.ToLocalTime().ToString("g"),receipt.Peer,
            receipt.Direction=="receive"?I18n.Get("Receiving", "8e6e9ad4d24a"):I18n.Get("Send", "079bef4e232f"),receipt.Kind,receipt.State]));
        window.Controls.Add(list);window.ShowDialog(this);
    }
}
