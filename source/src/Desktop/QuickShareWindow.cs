using MultiTunnelDL.Core;

internal sealed class QuickShareWindow:Form
{
    private sealed record Candidate(string? Id,string? Path,string Name,long Bytes,bool Folder=false);
    private readonly Engine engine;
    private readonly List<Candidate> selected=[];
    private readonly TextBox adapter=new(){Width=155,PlaceholderText="Adapter-IP",AccessibleName="Quick-Share-Sendeadapter"};
    private readonly TextBox receiver=new(){Width=155,PlaceholderText=I18n.Get("Recipient IP", "f5dfe7534c72"),AccessibleName=I18n.Get("Quick share receiver", "a49e2091efbd")};
    private readonly NumericUpDown port=new(){Minimum=0,Maximum=65535,Width=85,AccessibleName=I18n.Get("Quick share receiver port (0 = Select device)", "e87377da00b3")};
    private readonly TextBox sendName=new(){Width=165,Text="MultiTunnelDL",MaxLength=60,AccessibleName=I18n.Get("Own device name", "dac1716101db")};
    private readonly CheckBox wakeBluetooth=new(){Text=I18n.Get("Bluetooth wake-up", "34134de10cfd"),Checked=true,AutoSize=true};
    private readonly CheckBox sendBluetooth=new(){Text="Bluetooth Classic",AutoSize=true};
    private readonly CheckBox receiveBluetooth=new(){Text="Bluetooth Classic",AutoSize=true};
    private readonly CheckBox sendUpgrade=new(){Text=I18n.Get("Automatically switch to WLAN", "0f39912a8089"),AutoSize=true,Enabled=false};
    private readonly CheckBox sendDirectJoin=new(){Text=I18n.Get("Take over the WLAN direct group", "b6526aac7113"),AutoSize=true,Enabled=false,
        AccessibleDescription=I18n.Get("Only via a coupled Bluetooth device and a separately prepared WLAN card.", "35aef4bd8601")};
    private readonly Button sendDirectConfigure=MainWindow.Button("Gruppenadapter …");
    private readonly Button sendNativeDirectConfigure=MainWindow.Button(I18n.Get("Wi-Fi Direct Device …", "be0fad397d23"));
    private NearbyDirectJoinRequest? directJoin;
    private NearbyDirectOfferRequest? directOffer;
    private readonly CheckBox receiveDirectOffer=new(){Text=I18n.Get("Own WLAN direct group", "447210fe8b8f"),AutoSize=true,Enabled=false};
    private readonly Button receiveDirectConfigure=MainWindow.Button("Gruppenadapter …");
    private readonly CheckBox receiveUpgrade=new(){Text=I18n.Get("Automatically switch to WLAN", "0f39912a8089"),AutoSize=true,Enabled=false};
    private readonly CheckBox sendResume=new(){Text=I18n.Get("MultiTunnelDL Continuation", "7850db6f3755"),AutoSize=true,AccessibleDescription=I18n.Get("With compatible multi-tunnel DL receivers. SHA-256 check before and after transmission.", "31b77ea1f0a2")};
    private readonly CheckBox receiveResume=new(){Text=I18n.Get("MultiTunnelDL Continuation", "7850db6f3755"),AutoSize=true,AccessibleDescription=I18n.Get("Only for the already confirmed offer within this reception session.", "06c3b896000a")};
    private readonly CheckBox sendNativeResume=new(){Text=I18n.Get("Native Continuation", "cc9cb5242ade"),AutoSize=true,AccessibleDescription=I18n.Get("Native Quick Share file continuation with re-comparison code on each connection.", "8a7a4b4f3f83")};
    private readonly CheckBox receiveNativeResume=new(){Text=I18n.Get("Native Continuation", "cc9cb5242ade"),AutoSize=true,AccessibleDescription=I18n.Get("Same file list and new code confirmation for the current transfer.", "7d5f5d977c5c")};
    private readonly CheckBox sendConnectionsResume=new(){Text=I18n.Get("Resume connections", "a0dd4f0bdec4"),AutoSize=true,
        AccessibleDescription=I18n.Get("Resume file blocks after connection is terminated. Bluetooth requires a paired device; TCP requires a compatible session proof.", "cd5df7ebb0ac")};
    private readonly CheckBox receiveConnectionsResume=new(){Text=I18n.Get("Resume connections", "a0dd4f0bdec4"),AutoSize=true,
        AccessibleDescription=I18n.Get("Resume confirmed file transfer of the same session via paired Bluetooth devices or a tested private TCP path.", "7e91cdab38bc")};
    private readonly TextBox sendUpgradePeer=new(){Width=155,PlaceholderText=I18n.Get("Wi-Fi receiver IP", "f2b0cafc30a2"),AccessibleName=I18n.Get("Shared WLAN address of the receiver", "9f42eab1d632"),Enabled=false};
    private readonly TextBox receiveUpgradePeer=new(){Width=155,PlaceholderText=I18n.Get("WLAN transmitter IP", "fd35e2f1ca3d"),AccessibleName=I18n.Get("Shared WLAN address of the transmitter", "dc50f6abf5dc"),Enabled=false};
    private NearbyLanCandidate[] sendAlternatives=[],receiveAlternatives=[];
    private NearbyRecoveryPath[] sendRecovery=[],receiveRecovery=[];
    private readonly Button sendRecoveryButton=MainWindow.Button("Ersatzwege …"),receiveRecoveryButton=MainWindow.Button("Ersatzwege …");
    private WindowsDirectLease? upgradeLease;
    private readonly ListView files=new(){Dock=DockStyle.Fill,View=View.Details,MultiSelect=true,FullRowSelect=true,AccessibleName=I18n.Get("Files for sending", "472986ede436")};
    private readonly Label sendStatus=new(){Dock=DockStyle.Fill,UseMnemonic=false,AutoEllipsis=true,AccessibleName="Quick-Share-Sendestatus"};
    private readonly Label sendCode=new(){AutoSize=true,UseMnemonic=false,AccessibleName=I18n.Get("Own Quick Share Comparison Code", "7c4aa7c5b96b")};
    private readonly TextBox remoteCode=new(){Width=80,MaxLength=4,PlaceholderText="Code",AccessibleName=I18n.Get("Code in the contra-office", "d9a0109199c6")};
    private readonly Button startSend=MainWindow.Button(I18n.Get("Send …", "fcc2a19a906f"),true),confirmSend=MainWindow.Button(I18n.Get("Confirming code", "f5a079a41000")),stopSend=MainWindow.Button(I18n.Get("Cancel", "f7ff1178af20"));
    private readonly Button startText=MainWindow.Button(I18n.Get("Send text or link …", "aef14db4b3bd"));
    private readonly TextBox receiveAdapter=new(){Width=155,PlaceholderText="Adapter-IP",AccessibleName="Quick-Share-Empfangsadapter"};
    private readonly TextBox sender=new(){Width=155,PlaceholderText=I18n.Get("Transmitter IP", "ba6eeb8e91b8"),AccessibleName="Quick-Share-Sender"};
    private readonly TextBox receiveName=new(){Width=165,Text="MultiTunnelDL",MaxLength=60,AccessibleName=I18n.Get("Visible device name", "841ab15fc4c9")};
    private readonly TextBox folder=new(){Dock=DockStyle.Fill,AccessibleName=I18n.Get("Receiving folders", "9840d0dec9d2"),ReadOnly=true};
    private readonly NumericUpDown listenPort=new(){Minimum=0,Maximum=65535,Width=85,AccessibleName=I18n.Get("Receiving port (0 automatically)", "af9d117c5a65")};
    private readonly NumericUpDown minutes=new(){Minimum=1,Maximum=120,Value=10,Width=65,AccessibleName=I18n.Get("Reception time in minutes", "0c101cd69665")};
    private readonly NumericUpDown sizeMiB=new(){Minimum=1,Maximum=131072,Value=1024,Width=95,AccessibleName=I18n.Get("Maximum file size per offer in MiB", "de33cf9cd9cc")};
    private readonly CheckBox advertise=new(){Text=I18n.Get("Make it visible in the home network", "f893ea5367d7"),Checked=true,AutoSize=true};
    private readonly ListView offered=new(){Dock=DockStyle.Fill,View=View.Details,FullRowSelect=true,AccessibleName=I18n.Get("Offered Quick-Share files", "a2b2ab8adafe")};
    private readonly TextBox receivedText=new(){Multiline=true,ReadOnly=true,Dock=DockStyle.Fill,ScrollBars=ScrollBars.Vertical,AccessibleName=I18n.Get("Received message", "586a87f08361")};
    private readonly Panel receivedTextPanel=new(){Dock=DockStyle.Bottom,Height=125,Padding=new Padding(8),Visible=false};
    private readonly Label receiveStatus=new(){Dock=DockStyle.Fill,UseMnemonic=false,AutoEllipsis=true,AccessibleName="Quick-Share-Empfangsstatus"};
    private readonly Label receiveCode=new(){AutoSize=true,UseMnemonic=false,AccessibleName=I18n.Get("Receipt comparative code", "df13ca4ec517")};
    private readonly TextBox senderCode=new(){Width=80,MaxLength=4,PlaceholderText="Code",AccessibleName=I18n.Get("Transmitter code", "f8ec4ba0b20b")};
    private readonly Button startReceive=MainWindow.Button(I18n.Get("Open reception …", "246ac4938912"),true),stopReceive=MainWindow.Button(I18n.Get("End of reception", "d272240e9dbb")),
        approve=MainWindow.Button(I18n.Get("Accept code and offer", "e2f6f0b7edea"),true),reject=MainWindow.Button(I18n.Get("Decline", "7be75ced7162"));
    private readonly System.Windows.Forms.Timer timer=new(){Interval=250};
    private readonly CancellationTokenSource lifetime=new();
    private string? displayedOffer,displayedSendCode;
    private bool busy;

    internal QuickShareWindow(Engine engine,IEnumerable<string>? ids=null,WindowsDirectEndpoint? endpoint=null,int? peerPort=null)
    {
        this.engine=engine;
        if(endpoint!=null)
        {
            adapter.Text=receiveAdapter.Text=endpoint.Adapter;receiver.Text=sender.Text=endpoint.Peer;advertise.Checked=false;
        }
        if(peerPort is >=1 and <=65535)port.Value=peerPort.Value;
        ServicesWindow.Style(this,"Quick Share",new Size(1010,650));
        MinimumSize=new Size(640,470);FormBorderStyle=FormBorderStyle.Sizable;
        var tabs=new TabControl{Dock=DockStyle.Fill,AccessibleName="Quick Share"};
        var sendPage=new TabPage(I18n.Get("Send", "079bef4e232f"));var receivePage=new TabPage(I18n.Get("Receive", "20f20868a0fe"));
        tabs.TabPages.AddRange([sendPage,receivePage]);
        var addresses=new FlowLayoutPanel{Dock=DockStyle.Top,AutoSize=true,WrapContents=true,Padding=new Padding(8)};
        var discover=MainWindow.Button(I18n.Get("Searching for equipment …", "f5b1259f1c4f"));
        var sendRoutes=Command(I18n.Get("Other ways …", "be7310639181"),()=>{
            if(NearbyUpgradeChooser.Edit(this,engine,sendAlternatives,false,retain:RetainUpgrade) is {} paths)
            {sendAlternatives=paths;ReleaseUpgradeIfUnused();}
        });
        sendRoutes.Enabled=false;sendUpgrade.CheckedChanged+=(_,_)=>sendRoutes.Enabled=sendUpgrade.Checked;
        addresses.Controls.AddRange([adapter,receiver,port,discover,sendName,wakeBluetooth,sendBluetooth,sendUpgrade,sendUpgradePeer,sendRoutes,sendDirectJoin,sendDirectConfigure,
            sendNativeDirectConfigure,sendResume,sendNativeResume,sendConnectionsResume,sendRecoveryButton]);
        sendDirectConfigure.Enabled=sendNativeDirectConfigure.Enabled=false;
        sendDirectConfigure.Click+=(_,_)=>Safe(()=>ChooseDirectGroup(false));
        sendNativeDirectConfigure.Click+=(_,_)=>Safe(ChooseNativeDirectGroup);
        sendDirectJoin.CheckedChanged+=(_,_)=>{
            if(sendDirectJoin.Checked&&directJoin==null)
            {
                Safe(()=>ChooseDirectGroup(false));
                if(directJoin==null)sendDirectJoin.Checked=false;
            }
        };
        sendRecoveryButton.Click+=(_,_)=>Safe(()=>{
            if(NearbyRecoveryRoutesWindow.Edit(this,engine,sendRecovery,false,port.Value>0?(int)port.Value:53317) is {} paths)
            {sendRecovery=paths;ReleaseUpgradeIfUnused();}
        });
        sendResume.CheckedChanged+=(_,_)=>{if(sendResume.Checked)sendNativeResume.Checked=sendConnectionsResume.Checked=false;RefreshStatus();};
        sendNativeResume.CheckedChanged+=(_,_)=>{if(sendNativeResume.Checked)sendResume.Checked=sendConnectionsResume.Checked=false;RefreshStatus();};
        sendConnectionsResume.CheckedChanged+=(_,_)=>{if(sendConnectionsResume.Checked)sendResume.Checked=sendNativeResume.Checked=false;RefreshStatus();};
        var actions=Bar();
        Button add=Command(I18n.Get("Add files …", "a71730265cd2"),()=>ChooseFiles());
        actions.Controls.AddRange([add,Command(I18n.Get("Add folders …", "7a77602d30ee"),ChooseFolder),Command(I18n.Get("From download history …", "2d5c6a747ac5"),ChooseJobs),Command(I18n.Get("Remove selected", "6cf3c2bfc54c"),()=>
        {
            foreach(var row in files.SelectedItems.Cast<ListViewItem>().ToArray())if(row.Tag is Candidate item)selected.Remove(item);
            RenderFiles();
        }),startSend,startText,stopSend,Command(I18n.Get("History …", "5fb2f7b7bbf3"),History)]);
        files.Columns.Add(I18n.Get("File", "e9028a569297"),470);files.Columns.Add(I18n.Get("Size", "aedc3f80989a"),130);files.Columns.Add(I18n.Get("Origin", "514fce97d257"),170);
        var sendBottom=new TableLayoutPanel{Dock=DockStyle.Bottom,AutoSize=true,ColumnCount=1,RowCount=2,Padding=new Padding(8)};
        var verify=Bar();verify.Dock=DockStyle.Fill;verify.Controls.AddRange([sendCode,remoteCode,confirmSend]);
        sendBottom.Controls.Add(verify,0,0);sendBottom.Controls.Add(sendStatus,0,1);
        sendPage.Controls.AddRange([files,sendBottom,actions,addresses]);
        var receiveTop=new TableLayoutPanel{Dock=DockStyle.Top,AutoSize=true,ColumnCount=2,RowCount=3,Padding=new Padding(8)};
        receiveTop.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,145));receiveTop.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
        var receiveAddresses=Bar();receiveAddresses.Dock=DockStyle.Fill;
        var pickSender=MainWindow.Button(I18n.Get("Bluetooth device …", "fa78cf307d13"));
        var receiveRoutes=Command(I18n.Get("Other ways …", "be7310639181"),()=>{
            if(NearbyUpgradeChooser.Edit(this,engine,receiveAlternatives,false,retain:RetainUpgrade) is {} paths)
            {receiveAlternatives=paths;ReleaseUpgradeIfUnused();}
        });
        receiveRoutes.Enabled=false;receiveUpgrade.CheckedChanged+=(_,_)=>receiveRoutes.Enabled=receiveUpgrade.Checked;
        receiveAddresses.Controls.AddRange([receiveAdapter,sender,listenPort,receiveName,receiveBluetooth,pickSender,receiveUpgrade,receiveUpgradePeer,receiveRoutes,receiveDirectOffer,receiveDirectConfigure]);
        receiveDirectConfigure.Enabled=false;
        receiveDirectConfigure.Click+=(_,_)=>Safe(()=>ChooseDirectGroup(true));
        receiveDirectOffer.CheckedChanged+=(_,_)=>{
            if(receiveDirectOffer.Checked&&directOffer==null)
            {
                Safe(()=>ChooseDirectGroup(true));
                if(directOffer==null)receiveDirectOffer.Checked=false;
            }
        };
        ServicesWindow.Row(receiveTop,I18n.Get("Home network", "85b16dd40cad"),receiveAddresses,0);
        var folderRow=new TableLayoutPanel{Dock=DockStyle.Fill,AutoSize=true,ColumnCount=2};
        folderRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));folderRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        var chooseFolder=Command(I18n.Get("Folder …", "779b440cbf2e"),()=>
        {
            using var dialog=new FolderBrowserDialog{Description=I18n.Get("Select the existing receiving folder", "a02ca83207d9"),ShowNewFolderButton=false};
            if(dialog.ShowDialog(this)==DialogResult.OK)folder.Text=dialog.SelectedPath;
        });
        folderRow.Controls.Add(folder,0,0);folderRow.Controls.Add(chooseFolder,1,0);ServicesWindow.Row(receiveTop,I18n.Get("Destination", "f487ce396018"),folderRow,1);
        var limits=Bar();limits.Dock=DockStyle.Fill;
        limits.Controls.AddRange([minutes,new Label{Text=I18n.Get("Minutes", "135cc4d303fb"),AutoSize=true},sizeMiB,new Label{Text=I18n.Get("MiB per offer", "a9e6669006d6"),AutoSize=true},advertise,
            receiveResume,receiveNativeResume,receiveConnectionsResume,receiveRecoveryButton]);
        receiveRecoveryButton.Click+=(_,_)=>Safe(()=>{
            var current=engine.QuickReceiveCurrent();
            if(current.State is not ("idle" or "closed"))
            {
                MessageBox.Show(this,NearbyRecoveryRoutesWindow.Describe(current.Routes).Trim(),I18n.Get("Active TCP receiving paths", "9899fd38b752"));
                return;
            }
            if(NearbyRecoveryRoutesWindow.Edit(this,engine,receiveRecovery,false,listenPort.Value>0?(int)listenPort.Value:53317) is {} paths)
            {receiveRecovery=paths;ReleaseUpgradeIfUnused();}
        });
        receiveResume.CheckedChanged+=(_,_)=>{if(receiveResume.Checked)receiveNativeResume.Checked=receiveConnectionsResume.Checked=false;RefreshStatus();};
        receiveNativeResume.CheckedChanged+=(_,_)=>{if(receiveNativeResume.Checked)receiveResume.Checked=receiveConnectionsResume.Checked=false;RefreshStatus();};
        receiveConnectionsResume.CheckedChanged+=(_,_)=>{if(receiveConnectionsResume.Checked)receiveResume.Checked=receiveNativeResume.Checked=false;RefreshStatus();};
        ServicesWindow.Row(receiveTop,I18n.Get("Share", "3c540fe0d6fe"),limits,2);
        var receiveActions=Bar();receiveActions.Controls.AddRange([startReceive,stopReceive,receiveCode,senderCode,approve,reject]);
        var receiveBottom=new Panel{Dock=DockStyle.Bottom,Height=45,Padding=new Padding(8)};receiveBottom.Controls.Add(receiveStatus);
        offered.Columns.Add(I18n.Get("File", "e9028a569297"),470);offered.Columns.Add(I18n.Get("Size", "aedc3f80989a"),125);offered.Columns.Add(I18n.Get("Type", "1b024183cb33"),220);
        var copy=MainWindow.Button(I18n.Get("Copy text", "572cb2041d35"));copy.Dock=DockStyle.Bottom;
        copy.Click+=(_,_)=>Safe(()=>
        {
            if(receivedText.Text.Length>0)Clipboard.SetText(receivedText.Text);
        });
        receivedTextPanel.Controls.AddRange([receivedText,copy]);
        receivePage.Controls.AddRange([offered,receivedTextPanel,receiveBottom,receiveActions,receiveTop]);
        Controls.Add(tabs);
        if(ids!=null)AddJobs(ids);
        RenderFiles();
        discover.Click+=async (_,_)=>await Run(async ()=>
        {
            if(sendBluetooth.Checked)
            {
                if(await WindowsDeviceList.PickBluetooth(engine,this,lifetime.Token) is {} selectedDevice)receiver.Text=selectedDevice;
                return;
            }
            if(MessageBox.Show(this,I18n.Get("Eight seconds searching for Quick Share devices on your chosen home power adapter?", "86a7d16fe5b7")+
                (wakeBluetooth.Checked?(" " + I18n.Get("Bluetooth wake-up signal is requested during the search.", "2a47c7836c79")):""),
                "Quick Share",MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
            var peers=await engine.DiscoverQuickShare(new(adapter.Text.Trim(),Confirm:true,Wake:wakeBluetooth.Checked),lifetime.Token);
            if(IsDisposed || LocalSessionGuard.Covered)return;
            if(peers.Length==0)
            {
                var wake=engine.BluetoothWakeStatus();
                sendStatus.Text=I18n.Get("No visible devices found. Open Quick Share at the receiver or enter address and port.", "b9bcb138499a")+
                    (wakeBluetooth.Checked && wake is {Protocol:"quick-share",State:"unavailable" or "partial"}?(" " + I18n.Get("Bluetooth wake-up is currently limited.", "90562b679167")):"");
                return;
            }
            using var dialog=new Form();ServicesWindow.Style(dialog,I18n.Get("Quick-share devices", "58c353ea60e3"),new Size(630,395));
            var list=new ListView{Dock=DockStyle.Fill,View=View.Details,FullRowSelect=true,MultiSelect=false,AccessibleName=I18n.Get("Visible equipment", "09ee8b456660")};
            list.Columns.Add("Name",260);list.Columns.Add(I18n.Get("Address", "79e5cf20de0b"),175);list.Columns.Add(I18n.Get("Device", "b32db78620d9"),140);
            foreach(var candidate in peers)
                list.Items.Add(new ListViewItem([candidate.Name,candidate.Address+":"+candidate.Port,candidate.DeviceType switch{1=>I18n.Get("Telephone", "fa6906d76ee9"),2=>"Tablet",3=>"Computer",_=>I18n.Get("Device", "b32db78620d9")}]){Tag=candidate});
            var use=MainWindow.Button(I18n.Get("Select", "0bf1eddb22bf"),true);use.Dock=DockStyle.Bottom;use.Enabled=false;use.DialogResult=DialogResult.OK;
            list.SelectedIndexChanged+=(_,_)=>use.Enabled=list.SelectedItems.Count==1;
            dialog.Controls.AddRange([list,use]);dialog.AcceptButton=use;
            if(dialog.ShowDialog(this)==DialogResult.OK && list.SelectedItems.Count==1 && list.SelectedItems[0].Tag is QuickSharePeer peer)
            {receiver.Text=peer.Address;port.Value=peer.Port;sendStatus.Text=I18n.Get("Device selected. Compare the code displayed before shipment.", "74d8305345e4");}
        });
        pickSender.Click+=async (_,_)=>await Run(async ()=>
        {
            if(await WindowsDeviceList.PickBluetooth(engine,this,lifetime.Token) is {} chosen)
            {receiveBluetooth.Checked=true;sender.Text=chosen;}
        });
        sendBluetooth.CheckedChanged+=(_,_)=>
        {
            port.Enabled=wakeBluetooth.Enabled=!sendBluetooth.Checked;
            sendUpgrade.Enabled=sendDirectJoin.Enabled=sendDirectConfigure.Enabled=sendNativeDirectConfigure.Enabled=sendBluetooth.Checked;
            if(!sendBluetooth.Checked)sendUpgrade.Checked=sendDirectJoin.Checked=false;
            adapter.Enabled=!sendBluetooth.Checked || sendUpgrade.Checked;
            sendUpgradePeer.Enabled=sendBluetooth.Checked && sendUpgrade.Checked;
            receiver.PlaceholderText=sendBluetooth.Checked?I18n.Get("Bluetooth address", "a77fb62442d9"):I18n.Get("Recipient IP", "f5dfe7534c72");
        };
        sendUpgrade.CheckedChanged+=(_,_)=>{
            adapter.Enabled=!sendBluetooth.Checked || sendUpgrade.Checked;
            sendUpgradePeer.Enabled=sendBluetooth.Checked && sendUpgrade.Checked;
        };
        receiveBluetooth.CheckedChanged+=(_,_)=>{
            listenPort.Enabled=advertise.Enabled=!receiveBluetooth.Checked;
            receiveUpgrade.Enabled=receiveDirectOffer.Enabled=receiveDirectConfigure.Enabled=receiveBluetooth.Checked;
            if(!receiveBluetooth.Checked)receiveUpgrade.Checked=receiveDirectOffer.Checked=false;
            receiveAdapter.Enabled=!receiveBluetooth.Checked || receiveUpgrade.Checked;
            receiveUpgradePeer.Enabled=receiveBluetooth.Checked && receiveUpgrade.Checked;
            if(receiveBluetooth.Checked)advertise.Checked=false;
            sender.PlaceholderText=receiveBluetooth.Checked?I18n.Get("Bluetooth address", "a77fb62442d9"):I18n.Get("Transmitter IP", "ba6eeb8e91b8");
        };
        receiveUpgrade.CheckedChanged+=(_,_)=>{
            receiveAdapter.Enabled=!receiveBluetooth.Checked || receiveUpgrade.Checked;
            receiveUpgradePeer.Enabled=receiveBluetooth.Checked && receiveUpgrade.Checked;
        };
        startSend.Click+=(_,_)=>Safe(()=>StartSend(null));
        startText.Click+=(_,_)=>Safe(()=>
        {
            if(DeviceSharingWindow.AskText(this,I18n.Get("Quick Share · Text or Link", "396313a55468")) is {} text)StartSend(text);
        });
        confirmSend.Click+=(_,_)=>Safe(()=>
        {
            var state=engine.QuickShareCurrent();
            if(state.Id!=null && engine.ConfirmQuickShareCode(new(state.Id,remoteCode.Text.Trim(),true)))remoteCode.Clear();
        });
        stopSend.Click+=(_,_)=>Safe(()=>
        {
            var state=engine.QuickShareCurrent();if(state.Id!=null)engine.StopQuickShare(new(state.Id,true));
        });
        startReceive.Click+=async (_,_)=>await Run(StartReceive);
        stopReceive.Click+=async (_,_)=>await Run(async ()=>
        {
            var state=engine.QuickReceiveCurrent();if(state.Id!=null)await engine.StopQuickReceive(new(state.Id,true),lifetime.Token);
        });
        approve.Click+=(_,_)=>Safe(()=>Approve(true));reject.Click+=(_,_)=>Safe(()=>Approve(false));
        remoteCode.TextChanged+=(_,_)=>RefreshStatus();
        senderCode.TextChanged+=(_,_)=>RefreshStatus();
        timer.Tick+=(_,_)=>RefreshStatus();timer.Start();RefreshStatus();
        FormClosing+=(_,_)=>lifetime.Cancel();
        FormClosed+=(_,_)=>{ReleaseUpgradeAfterClose();timer.Stop();timer.Dispose();lifetime.Dispose();};
    }
    private static FlowLayoutPanel Bar()=>new(){Dock=DockStyle.Top,AutoSize=true,WrapContents=true,Padding=new Padding(5)};
    private Button Command(string text,Action action){var button=MainWindow.Button(text);button.Click+=(_,_)=>Safe(action);return button;}
    private void Safe(Action action)
    {
        if(busy || LocalSessionGuard.Covered || LocalUsers.Locked)return;
        try{action();}catch(Exception error)when(error is not OutOfMemoryException)
        {MessageBox.Show(this,I18n.Display(error.Message),"Quick Share",MessageBoxButtons.OK,MessageBoxIcon.Information);}
    }
    private async Task Run(Func<Task> action)
    {
        if(busy || LocalSessionGuard.Covered)return;
        busy=true;
        try{await action();}
        catch(Exception error)when(error is not OutOfMemoryException)
        {if(!IsDisposed)MessageBox.Show(this,I18n.Display(error.Message),"Quick Share",MessageBoxButtons.OK,MessageBoxIcon.Information);}
        finally{busy=false;if(!IsDisposed)RefreshStatus();}
    }
    private void RefreshStatus()
    {
        if(IsDisposed)return;
        if(LocalSessionGuard.Covered || LocalUsers.Locked){receivedText.Clear();receivedTextPanel.Visible=false;displayedOffer=null;offered.Items.Clear();return;}
        try
        {
            var sending=engine.QuickShareCurrent();
            bool active=SendingActive(sending.State);
            startSend.Enabled=startText.Enabled=!busy && !active;stopSend.Enabled=active;confirmSend.Enabled=sending.State=="awaiting-code" && remoteCode.TextLength==4;
            sendResume.Enabled=sendNativeResume.Enabled=sendConnectionsResume.Enabled=!active;
            sendDirectJoin.Enabled=sendDirectConfigure.Enabled=sendNativeDirectConfigure.Enabled=!active&&sendBluetooth.Checked;
            sendRecoveryButton.Enabled=!active && (sendResume.Checked||sendNativeResume.Checked||sendConnectionsResume.Checked);
            string? code=sending.State=="awaiting-code"?sending.Id+":"+sending.Reconnects+":"+sending.Code:null;
            if(code!=displayedSendCode){displayedSendCode=code;remoteCode.Clear();}
            sendCode.Text=sending.Code==null?"":"Vergleichscode "+sending.Code;
            if(sending.Id!=null)
                sendStatus.Text=Stage(sending.State)+" · "+sending.Completed+"/"+sending.Total+" · "+
                    TheaterMediaOptionsWindow.Bytes(sending.Bytes)+" / "+TheaterMediaOptionsWindow.Bytes(sending.TotalBytes)+
                    (sending.Transport==null?"":" · "+sending.Transport)+
                    (sending.Route==null?"":" · "+sending.Route.Adapter+" → "+sending.Route.Peer)+
                    ContinuationStatus(sending.Resumable,sending.ContinuationProtocol,sending.Reconnects)+
                    (sending.Name==null?"":" · "+sending.Name)+(sending.Issue==null?"":" · "+sending.Issue);
            var receiving=engine.QuickReceiveCurrent();
            bool listening=receiving.State is not ("idle" or "closed");
            if(!active&&!listening)ReleaseUpgradeIfUnused();
            startReceive.Enabled=!busy && !listening;stopReceive.Enabled=listening;
            receiveResume.Enabled=receiveNativeResume.Enabled=receiveConnectionsResume.Enabled=!listening;
            receiveDirectOffer.Enabled=receiveDirectConfigure.Enabled=!listening&&receiveBluetooth.Checked;
            receiveRecoveryButton.Enabled=listening?receiving.Routes is {Length:>0}:receiveResume.Checked||receiveNativeResume.Checked||receiveConnectionsResume.Checked;
            receiveRecoveryButton.Text=listening?I18n.Get("Active TCP pathways …", "ee455a4c33d8"):"Ersatzwege …";
            receiveStatus.Text=Stage(receiving.State)+(listening?" · "+(receiving.Transport??receiving.Adapter+":"+receiving.Port)+" · "+
                TheaterMediaOptionsWindow.Bytes(receiving.Received)+" empfangen":"")+
                (receiving.Discovery=="announced"?(" " + I18n.Get("· Visible on the home network", "7059890e019c")):receiving.Discovery=="unavailable"?(" " + I18n.Get("· Device detection not available", "1f13c329ac3c")):"")+
                ContinuationStatus(receiving.Resumable,receiving.ContinuationProtocol,receiving.Reconnects)+
                (receiving.Route==null?"":" · "+receiving.Route.Adapter+" → "+receiving.Route.Peer)+
                (receiving.Issue==null?"":" · "+receiving.Issue);
            string? offer=receiving.Offer?.Revision;
            if(offer!=displayedOffer)
            {
                displayedOffer=offer;senderCode.Clear();offered.Items.Clear();
                if(receiving.Offer!=null)
                    foreach(var file in receiving.Offer.Files)
                        offered.Items.Add(new ListViewItem([file.Name,TheaterMediaOptionsWindow.Bytes(file.Bytes),
                            file.Type+(file.ExpectedSha256==null?"":" · SHA-256")]));
            }
            receiveCode.Text=receiving.Offer==null?"":receiving.Offer.Name+" · Code "+receiving.Offer.Code+
                (receiving.Offer.Continuation?(" " + I18n.Get("· Continuation ·", "973033055a49") + " ")+TheaterMediaOptionsWindow.Bytes(receiving.Offer.ExistingBytes)+(" " + I18n.Get("already received", "38c25da8fcba")):
                    receiving.Offer.NativeResume?(" " + I18n.Get("· Native continuation allowed with new code", "87b4150f86e4")):
                    receiving.Offer.ConnectionsResume?(receiving.Offer.ConnectionsVersion>=4?
                        (" " + I18n.Get("· Connections file block continuation allowed", "0b991d252775")):(" " + I18n.Get("Connections connection continuation allowed", "623921abc7d5"))):
                    receiving.Offer.Resumable?(" " + I18n.Get("· Continuation of the same offer allowed", "db4357c0647f")):"");
            approve.Enabled=offer!=null && senderCode.TextLength==4;reject.Enabled=offer!=null;
            string text=receiving.LastMessage??"";
            if(receivedText.Text!=text)receivedText.Text=text;
            receivedTextPanel.Visible=text.Length>0;
        }
        catch(Exception error)when(error is not OutOfMemoryException){}
    }
    private void RetainUpgrade(WindowsDirectLease lease)
    {upgradeLease?.Dispose();upgradeLease=lease;}
    private void ReleaseUpgradeIfUnused()
    {
        if(upgradeLease is not {} lease||sendAlternatives.Concat(receiveAlternatives).Any(path=>lease.Includes(path.Adapter,path.Peer,path.AdapterId))||
            sendRecovery.Concat(receiveRecovery).Any(path=>lease.Includes(path.Adapter,path.Peer,path.AdapterId)))return;
        if(SendingActive(engine.QuickShareCurrent().State)||
            engine.QuickReceiveCurrent().State is not ("idle" or "closed"))return;
        lease.Dispose();upgradeLease=null;
    }
    private void ReleaseUpgradeAfterClose()
    {
        if(upgradeLease is not {} lease)return;
        upgradeLease=null;
        try
        {
            var owner=engine;
            string? sendingId=owner.QuickShareCurrent().Id,receivingId=owner.QuickReceiveCurrent().Id;
            lease.ReleaseWhenTransferEnds(()=>{
                var sending=owner.QuickShareCurrent();var receiving=owner.QuickReceiveCurrent();
                return sendingId!=null&&sending.Id==sendingId&&SendingActive(sending.State)||
                    receivingId!=null&&receiving.Id==receivingId&&receiving.State is not ("idle" or "closed");
            });
        }
        catch(Exception error)when(error is not OutOfMemoryException){lease.Dispose();}
    }
    private sealed record DirectCard(PrivateWifiCard Card)
    {
        public override string ToString()=>Card.Name+" · "+(Card.Ready?Card.Address??"Ready":Card.Issue);
    }
    private void ChooseDirectGroup(bool receiving)
    {
        using var dialog=new Form();
        ServicesWindow.Style(dialog,receiving?I18n.Get("Offering Direct WLAN Group", "9f2f8c162444"):I18n.Get("Take over the WLAN direct group", "b6526aac7113"),new Size(610,270));
        var cards=new ComboBox{DropDownStyle=ComboBoxStyle.DropDownList,Dock=DockStyle.Top,AccessibleName=I18n.Get("Dedicated WLAN group adapter", "41d546dcdac1")};
        var peer=new TextBox{Dock=DockStyle.Top,PlaceholderText=I18n.Get("IPv4 address of the direct WLAN group", "b0b796b47cf4"),AccessibleName=I18n.Get("Released WLAN group counterpart", "1144afb6b2e9"),Text=(receiving?directOffer?.Peer:directJoin?.Peer)??""};
        var status=new Label{Dock=DockStyle.Top,AutoSize=true,Text=receiving?I18n.Get("The free Wi-Fi card is only used during the confirmed Bluetooth transfer for a private group.", "eb68a30d7580"):I18n.Get("Only a free, separately prepared card with a static private address and without a standard gateway, DHCP or DNS can be used.", "01e958ba8fc4")};
        var apply=MainWindow.Button(I18n.Get("Apply", "936378b371b9"),true);apply.Dock=DockStyle.Bottom;
        var cancel=MainWindow.Button(I18n.Get("Cancel", "f7ff1178af20"));cancel.Dock=DockStyle.Bottom;cancel.DialogResult=DialogResult.Cancel;
        foreach(var card in receiving?Engine.QuickShareDirectOwnerAdapters():Engine.QuickShareDirectAdapters())cards.Items.Add(new DirectCard(card));
        if(cards.Items.Count>0)cards.SelectedIndex=0;
        string? adapterId=receiving?directOffer?.AdapterId:directJoin?.AdapterId;
        if(adapterId!=null)
            for(int i=0;i<cards.Items.Count;i++)
                if(cards.Items[i] is DirectCard choice&&choice.Card.Id==adapterId)cards.SelectedIndex=i;
        void Refresh()=>apply.Enabled=cards.SelectedItem is DirectCard {Card.Ready:true}&&
            System.Net.IPAddress.TryParse(peer.Text.Trim(),out var address)&&address.AddressFamily==System.Net.Sockets.AddressFamily.InterNetwork;
        cards.SelectedIndexChanged+=(_,_)=>Refresh();peer.TextChanged+=(_,_)=>Refresh();Refresh();
        apply.Click+=(_,_)=>dialog.DialogResult=DialogResult.OK;
        dialog.Controls.AddRange([status,peer,cards,cancel,apply]);dialog.AcceptButton=apply;dialog.CancelButton=cancel;
        if(dialog.ShowDialog(this)==DialogResult.OK&&cards.SelectedItem is DirectCard selected&&selected.Card.Ready)
        {
            if(receiving)
            {
                directOffer=new(selected.Card.Id,peer.Text.Trim());receiveDirectOffer.Checked=true;
                receiveDirectConfigure.Text=selected.Card.Name+" …";
            }
            else
            {
                directJoin=new(selected.Card.Id,peer.Text.Trim());sendDirectJoin.Checked=true;
                sendDirectConfigure.Text=selected.Card.Name+" …";
                sendNativeDirectConfigure.Text=I18n.Get("Wi-Fi Direct Device …", "be0fad397d23");
            }
        }
    }

    private sealed record DirectDevice(WindowsNearbyDevice Device)
    {
        public override string ToString()=>Device.Name;
    }
    private void ChooseNativeDirectGroup()
    {
        using var dialog=new Form();
        ServicesWindow.Style(dialog,I18n.Get("Coupled Wi-Fi Direct Device", "cdf9873d0846"),new Size(610,350));
        using var discovery=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        var cards=new ComboBox{Dock=DockStyle.Top,DropDownStyle=ComboBoxStyle.DropDownList,AccessibleName=I18n.Get("Free WLAN card", "4d435446d18c")};
        var devices=new ComboBox{Dock=DockStyle.Top,DropDownStyle=ComboBoxStyle.DropDownList,AccessibleName=I18n.Get("Coupled Wi-Fi Direct Device", "cdf9873d0846")};
        var peer=new TextBox{Dock=DockStyle.Top,PlaceholderText=I18n.Get("Private IPv4 address of the counterpart", "e8d1c0051e46"),
            AccessibleName=I18n.Get("Confirmed Wi-Fi Direct counterpart", "8c43b1ecc008"),Text=directJoin?.Peer??""};
        var status=new Label{Dock=DockStyle.Top,AutoSize=true,Text=I18n.Get("Select a free individual WLAN card and an already coupled counterpart.", "357a88570804")};
        var find=MainWindow.Button(I18n.Get("Finding Coupled Devices", "51c62cc998fb"));find.Dock=DockStyle.Top;
        var apply=MainWindow.Button(I18n.Get("Apply", "936378b371b9"),true);apply.Dock=DockStyle.Bottom;
        var cancel=MainWindow.Button(I18n.Get("Cancel", "f7ff1178af20"));cancel.Dock=DockStyle.Bottom;cancel.DialogResult=DialogResult.Cancel;
        foreach(var card in Engine.QuickShareDirectOwnerAdapters())cards.Items.Add(new DirectCard(card));
        if(cards.Items.Count>0)cards.SelectedIndex=0;
        for(int i=0;i<cards.Items.Count;i++)
            if(cards.Items[i] is DirectCard choice&&choice.Card.Id==directJoin?.AdapterId)cards.SelectedIndex=i;
        void Refresh()=>apply.Enabled=cards.SelectedItem is DirectCard {Card.Ready:true}&&devices.SelectedItem is DirectDevice&&
            System.Net.IPAddress.TryParse(peer.Text.Trim(),out var address)&&address.AddressFamily==System.Net.Sockets.AddressFamily.InterNetwork;
        cards.SelectedIndexChanged+=(_,_)=>Refresh();devices.SelectedIndexChanged+=(_,_)=>Refresh();
        peer.TextChanged+=(_,_)=>Refresh();
        find.Click+=async (_,_)=>{
            find.Enabled=false;devices.Items.Clear();Refresh();status.Text=I18n.Get("Coupled devices are sought …", "5d20069bfaee");
            try
            {
                var found=await engine.DiscoverWindowsDevices(new("wifi-direct",8,true),discovery.Token);
                if(dialog.IsDisposed||discovery.IsCancellationRequested)return;
                foreach(var device in found.Where(value=>value.Paired))devices.Items.Add(new DirectDevice(device));
                for(int i=0;i<devices.Items.Count;i++)
                    if(devices.Items[i] is DirectDevice choice&&choice.Device.Id==directJoin?.NativeDevice)devices.SelectedIndex=i;
                if(devices.Items.Count>0&&devices.SelectedIndex<0)devices.SelectedIndex=0;
                status.Text=devices.Items.Count==0?I18n.Get("No already coupled devices found.", "ae3f3e3f7b72"):I18n.Get("Connected device and private IPv4 address confirm.", "4f1aeb7f6719");
            }
            catch(OperationCanceledException)when(discovery.IsCancellationRequested){}
            catch(Exception error)when(error is not OutOfMemoryException)
            {if(!dialog.IsDisposed&&!discovery.IsCancellationRequested)status.Text=I18n.Display(error.Message);}
            finally{if(!dialog.IsDisposed&&!discovery.IsCancellationRequested){find.Enabled=true;Refresh();}}
        };
        dialog.FormClosed+=(_,_)=>discovery.Cancel();
        apply.Click+=(_,_)=>dialog.DialogResult=DialogResult.OK;
        dialog.Controls.AddRange([status,peer,devices,find,cards,cancel,apply]);dialog.AcceptButton=apply;dialog.CancelButton=cancel;
        Refresh();
        if(dialog.ShowDialog(this)==DialogResult.OK&&cards.SelectedItem is DirectCard selectedCard&&devices.SelectedItem is DirectDevice selectedDevice)
        {
            directJoin=new(selectedCard.Card.Id,peer.Text.Trim(),selectedDevice.Device.Id);
            sendDirectJoin.Checked=true;
            sendDirectConfigure.Text="Gruppenadapter …";
            sendNativeDirectConfigure.Text=selectedDevice.Device.Name+" …";
        }
    }

    private void StartSend(string? text)
    {
        var request=new QuickShareRequest(adapter.Text.Trim(),receiver.Text.Trim(),(int)port.Value,
            text==null?selected.Select(file=>file.Id).OfType<string>().ToArray():null,
            text==null?selected.Where(file=>!file.Folder).Select(file=>file.Path).OfType<string>().ToArray():null,sendName.Text,Text:text,
            Folders:text==null?selected.Where(file=>file.Folder).Select(file=>file.Path).OfType<string>().ToArray():null,Bluetooth:sendBluetooth.Checked,
            Upgrade:sendBluetooth.Checked && sendUpgrade.Checked?
                NearbyUpgradeChooser.Path(adapter.Text.Trim(),sendUpgradePeer.Text.Trim(),null,sendAlternatives):null,
            Resume:text==null&&sendResume.Checked,RecoveryRoutes:text==null&&(sendResume.Checked||sendNativeResume.Checked||sendConnectionsResume.Checked)?sendRecovery:null,
            NativeResume:text==null&&sendNativeResume.Checked,ConnectionsResume:text==null&&sendConnectionsResume.Checked,
            DirectJoin:sendBluetooth.Checked&&sendDirectJoin.Checked?directJoin:null);
        var review=engine.PreviewQuickShare(request);
        if(MessageBox.Show(this,$"{(text==null?review.Files.Length+(" " + I18n.Get("Files", "09cce161bf4c")):I18n.Get("Message", "53367bc65275"))} an {review.Receiver}{(review.Bluetooth?(" " + I18n.Get("via Bluetooth", "02889c3f363f")):":"+review.Port)} Offering?\r\n\r\n"+
            string.Join("\r\n",review.Files.Select(file=>file.Name))+
            NearbyUpgradeChooser.Describe(review.Upgrade)+(review.DirectJoin==null?"":("\r\n\r\n" + I18n.Get("Coupled Bluetooth device may be used once for a direct WLAN group on", "cc08b77c188e") + " ")+review.DirectJoin.Adapter.Name+(" " + I18n.Get("with the confirmed address", "9c877c02e96c") + " ")+review.DirectJoin.Peer+
                (review.DirectJoin.DeviceName==null?"":(" " + I18n.Get("and the coupled device", "79f99aa1947b") + " ")+review.DirectJoin.DeviceName)+" anbieten. ") +(review.Resume?
                ("\r\n\r\n" + I18n.Get("If the connection is terminated, the same confirmed recipient may continue up to three times.", "6ae2dfba45ad")):"")+
            (review.NativeResume?("\r\n\r\n" + I18n.Get("The native counterpart can continue confirmed sub-areas. Each new connection requires a new comparison code.", "6e0083507296")):"")+
            (review.ConnectionsResume?("\r\n\r\n" + I18n.Get("Connections resume allows up to three reconnections of the same confirmed transmission.", "d9bea193a445") + " ")+
                I18n.Get("Bluetooth requires a pairing beforehand; TCP requires a compatible session proof.", "e7dda159e3f4"):"")+
            NearbyRecoveryRoutesWindow.Describe(review.RecoveryRoutes),
            "Quick Share",MessageBoxButtons.YesNo,
            MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
        remoteCode.Clear();engine.StartQuickShare(request with{Revision=review.Revision,Confirm=true});RefreshStatus();
    }
    private async Task StartReceive()
    {
        var request=new QuickShareReceiveRequest(receiveAdapter.Text.Trim(),sender.Text.Trim(),folder.Text,receiveName.Text,
            (int)listenPort.Value,(int)minutes.Value,(long)sizeMiB.Value*1024*1024,advertise.Checked,Bluetooth:receiveBluetooth.Checked,
            Upgrade:receiveBluetooth.Checked && receiveUpgrade.Checked?
                NearbyUpgradeChooser.Path(receiveAdapter.Text.Trim(),receiveUpgradePeer.Text.Trim(),null,receiveAlternatives):null,
            Resume:receiveResume.Checked,RecoveryRoutes:receiveResume.Checked||receiveNativeResume.Checked||receiveConnectionsResume.Checked?receiveRecovery:null,
            NativeResume:receiveNativeResume.Checked,ConnectionsResume:receiveConnectionsResume.Checked,
            DirectOffer:receiveBluetooth.Checked&&receiveDirectOffer.Checked?directOffer:null);
        var review=engine.PreviewQuickReceive(request);
        if(MessageBox.Show(this,$"{I18n.Get("Files of", "1f13b605cfd2")} {review.Sender} {I18n.Get("For", "cd23c4c603b3")} {review.Minutes} {I18n.Get("Received minutes? Every offer must be accepted with the comparison code.", "4986d093a692")}"+
            NearbyUpgradeChooser.Describe(review.Upgrade)+(review.DirectOffer==null?"":("\r\n\r\n" + I18n.Get("The coupled Bluetooth device may have a temporary WLAN direct group on", "e5577c6bb116") + " ")+review.DirectOffer.Adapter.Name+(" " + I18n.Get("For", "cd23c4c603b3") + " ")+review.DirectOffer.Peer+" nutzen.")+(review.Resume?
                ("\r\n\r\n" + I18n.Get("Once confirmed, a file transfer may continue within this session.", "c59baea75e98")):"")+
            (review.NativeResume?("\r\n\r\n" + I18n.Get("A native continuation of the same file list requires a new comparison code.", "ff534b21d258")):"")+
            (review.ConnectionsResume?("\r\n\r\n" + I18n.Get("Connections resume allows the same confirmed session to continue the file until the verified block level.", "1ca914a6cc90") + " ")+
                I18n.Get("Bluetooth requires a pairing beforehand; TCP requires a compatible session proof.", "e7dda159e3f4"):"")+
            NearbyRecoveryRoutesWindow.Describe(review.RecoveryRoutes),
            "Quick Share",MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
        await engine.StartQuickReceive(request with{Revision=review.Revision,Confirm=true},lifetime.Token);
    }
    private void Approve(bool accept)
    {
        var state=engine.QuickReceiveCurrent();
        if(state.Id==null || state.Offer==null)return;
        engine.ApproveQuickReceive(new(state.Id,state.Offer.Id,state.Offer.Revision,accept?senderCode.Text.Trim():null,accept,true));
        senderCode.Clear();
    }
    private void RenderFiles()
    {
        files.Items.Clear();
        foreach(var item in selected)files.Items.Add(new ListViewItem([item.Name,TheaterMediaOptionsWindow.Bytes(item.Bytes),
            item.Folder?I18n.Get("Local folder", "232bf113dc1b"):item.Id==null?I18n.Get("Local file", "1f4c4343d60b"):I18n.Get("Download history", "5b1d5fe428af")]){Tag=item});
        sendStatus.Text=selected.Count+(" " + I18n.Get("Entries selected.", "a7811b8c5e82"));
    }
    private void ChooseFolder()
    {
        using var picker=new FolderBrowserDialog{Description=I18n.Get("Select folders including subfolders", "531747bc5f74")};
        if(picker.ShowDialog(this)!=DialogResult.OK || selected.Count>=32)return;
        string folder=Path.TrimEndingDirectorySeparator(LocalShareFiles.ValidatePath(picker.SelectedPath));
        if(selected.Any(item=>item.Path!=null && item.Path.Equals(folder,StringComparison.OrdinalIgnoreCase)))return;
        var members=LocalSendProtocol.FolderFiles(folder).Take(33).ToArray();
        if(members.Length is <1 or >32)throw new FormatException(I18n.Get("The folder must contain 1 to 32 files.", "8575d832c29c"));
        selected.Add(new(null,folder,Path.GetFileName(folder),members.Sum(member=>new FileInfo(member.Path).Length),true));
        RenderFiles();
    }
    private void ChooseFiles()
    {
        using var dialog=new OpenFileDialog{CheckFileExists=true,Multiselect=true,RestoreDirectory=true};
        if(dialog.ShowDialog(this)!=DialogResult.OK)return;
        foreach(string path in dialog.FileNames)
        {
            if(selected.Count>=32)break;
            using var file=LocalShareFiles.Open(path);
            if(!selected.Any(item=>string.Equals(item.Path,file.Name,StringComparison.OrdinalIgnoreCase)))
                selected.Add(new(null,file.Name,Path.GetFileName(file.Name),file.Length));
        }
        RenderFiles();
    }
    private void AddJobs(IEnumerable<string> ids)
    {
        var rows=engine.Snapshot().Jobs;
        foreach(string id in ids)
        {
            if(selected.Count>=32)break;
            var job=rows.FirstOrDefault(item=>item.Id==id && item.Status=="Finished");
            if(job==null || !File.Exists(job.File) || selected.Any(item=>item.Id==id))continue;
            using var file=LocalShareFiles.Open(job.File);
            selected.Add(new(id,null,Path.GetFileName(file.Name),file.Length));
        }
    }
    private void ChooseJobs()
    {
        using var dialog=new Form();ServicesWindow.Style(dialog,I18n.Get("Select finished downloads", "e88a3baa9b14"),new Size(670,460));
        var list=new ListView{Dock=DockStyle.Fill,CheckBoxes=true,View=View.Details,AccessibleName=I18n.Get("Ready downloads", "acd8b0003f39")};
        list.Columns.Add(I18n.Get("File", "e9028a569297"),420);list.Columns.Add(I18n.Get("Size", "aedc3f80989a"),140);
        foreach(var job in engine.Snapshot().Jobs.Where(item=>item.Status=="Finished" && File.Exists(item.File)).Take(2000))
            list.Items.Add(new ListViewItem([Path.GetFileName(job.File),TheaterMediaOptionsWindow.Bytes(job.Bytes)]){Tag=job.Id});
        var use=MainWindow.Button(I18n.Get("Apply", "936378b371b9"),true);use.Dock=DockStyle.Bottom;use.DialogResult=DialogResult.OK;
        dialog.Controls.AddRange([list,use]);dialog.AcceptButton=use;
        if(dialog.ShowDialog(this)==DialogResult.OK)AddJobs(list.CheckedItems.Cast<ListViewItem>().Select(row=>(string)row.Tag!));
        RenderFiles();
    }
    private void History()
    {
        using var dialog=new Form();ServicesWindow.Style(dialog,I18n.Get("Quick share history", "9c7fc5f174c7"),new Size(850,440));
        var rows=new ListView{Dock=DockStyle.Fill,View=View.Details,AccessibleName=I18n.Get("Quick share history", "9c7fc5f174c7")};
        rows.Columns.Add(I18n.Get("Time", "74f24931f4dc"),145);rows.Columns.Add(I18n.Get("Device", "b32db78620d9"),145);rows.Columns.Add(I18n.Get("Direction", "73ea47c950ba"),100);rows.Columns.Add("Status",190);rows.Columns.Add(I18n.Get("Files", "09cce161bf4c"),245);
        foreach(var item in engine.QuickShareHistory())
            rows.Items.Add(new ListViewItem([item.Finished.LocalDateTime.ToString("g"),item.Peer,item.Direction=="send"?I18n.Get("Send", "079bef4e232f"):I18n.Get("Receive", "20f20868a0fe"),
                Stage(item.State)+(item.Reconnects>0?" · "+item.Reconnects+" Neuversuche":""),string.Join(" · ",item.Files.Select(file=>file.Name))]));
        var close=MainWindow.Button(I18n.Get("Close", "b808f6e97075"));close.Dock=DockStyle.Bottom;close.DialogResult=DialogResult.Cancel;
        dialog.Controls.AddRange([rows,close]);dialog.CancelButton=close;dialog.ShowDialog(this);
    }
    private static bool SendingActive(string state)=>state is "preparing" or "connecting" or "awaiting-code" or "awaiting-receiver" or
        "sending" or "awaiting-acknowledgement" or "reconnecting" or "resuming";
    private static string ContinuationStatus(bool enabled,string? protocol,int attempts)
    {
        if(protocol=="connections-unavailable")return (" " + I18n.Get("· Connections resumption not available", "cc50e86b811b"));
        if(!enabled)return "";
        string name=protocol switch{"native-sharing"=>I18n.Get("Native Continuation", "cc9cb5242ade"),"connections"=>I18n.Get("Connections file block continuation", "f584d819c435"),
            "connections-reconnect"=>I18n.Get("Connections connection continuation", "ee66359bdf5c"),_=>"Fortsetzbar"};
        return " · "+name+" ("+attempts+" Neuversuche)";
    }
    private static string Stage(string state)=>state switch
    {
        "idle"=>"Ready","preparing"=>I18n.Get("Files are checked", "d13a3480dc2a"),"connecting"=>I18n.Get("Connection is established", "fb36fcdfb2e0"),"awaiting-code"=>I18n.Get("Compare code on both devices", "0c5ee6aab2a1"),
        "reconnecting"=>I18n.Get("Confirmed connection will be re-established", "673f4ef3df6e"),
        "resuming"=>I18n.Get("Received file blocks are matched", "fa72923b66a4"),
        "awaiting-receiver"=>I18n.Get("Wait for acceptance", "83d341566207"),"sending"=>I18n.Get("Files are sent", "bde42bf48290"),"awaiting-acknowledgement"=>I18n.Get("Waiting for acknowledgement of receipt", "b3a800483d26"),
        "acknowledged"=>I18n.Get("Receipt confirmed", "b99c1293f44d"),"sent-unconfirmed"=>I18n.Get("Sent · Reception unconfirmed", "9048c00610ab"),"cancelled"=>"Canceled","timed-out"=>I18n.Get("Time limit reached", "407e1a8d1790"),
        "rejected"=>I18n.Get("Rejected", "a9148e8654e8"),"partial"=>I18n.Get("Partial transfer", "a1a1f765da76"),"failed"=>I18n.Get("Error", "f6cc01cb7edb"),"listening"=>I18n.Get("Wait for the broadcaster", "8748f63ab14f"),
        "awaiting-approval"=>I18n.Get("Check the files for the", "1086daf06fd5"),"receiving"=>I18n.Get("File reception is ongoing", "3b5402520c17"),"received"=>I18n.Get("Received files", "16c6b0b8a677"),"closed"=>I18n.Get("Reception ended", "57eaa9f1c8b6"),_=>state
    };
}
