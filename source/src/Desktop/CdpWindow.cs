using MultiTunnelDL.Core;

internal sealed class CdpWindow:Form
{
    private sealed record AdapterChoice(LocalLinkAdapter Adapter)
    {public override string ToString()=>Adapter.Name+" · "+Adapter.Address;}
    private readonly Engine engine;
    private readonly List<string> items=[],paths=[];
    private readonly ComboBox sendAdapter=Adapter("Sendeadapter"),receiveAdapter=Adapter("Empfangsadapter");
    private readonly TextBox receiver=new(){Width=190,PlaceholderText=I18n.Get("Recipient IP", "f5dfe7534c72"),AccessibleName=I18n.Get("Nearby-sharing recipients", "54f20f79abf7")};
    private readonly TextBox sender=new(){Width=190,PlaceholderText=I18n.Get("Transmitter IP", "ba6eeb8e91b8"),AccessibleName="Nearby-Sharing-Sender"};
    private readonly NumericUpDown sendPort=Port(I18n.Get("Recipient port", "1257ee3b0550")),receivePort=Port("Empfangsport");
    private readonly TextBox device=new(){Width=175,Text="MultiTunnelDL",MaxLength=60,AccessibleName=I18n.Get("Own device name", "dac1716101db")};
    private readonly TextBox receiveName=new(){Width=175,Text="MultiTunnelDL",MaxLength=60,AccessibleName=I18n.Get("Own receiving name", "7a5181d0e2c9")};
    private readonly TextBox sendPin=new(){Dock=DockStyle.Fill,PlaceholderText="Optional: SHA-256",AccessibleName=I18n.Get("Expected receiver fingerprint", "546d5853606a")};
    private readonly TextBox receivePin=new(){Dock=DockStyle.Fill,PlaceholderText="Optional: SHA-256",AccessibleName=I18n.Get("Expected transmitter fingerprint", "2ff44f9e0a9f")};
    private readonly ListView files=FileList(I18n.Get("Files for sending", "472986ede436")),offered=FileList(I18n.Get("Files offered", "fdc2b23e9f9f"));
    private readonly TextBox own=new(){Dock=DockStyle.Fill,ReadOnly=true,AccessibleName=I18n.Get("Own certificate fingerprint", "84fe3c1196a5")};
    private readonly TextBox peer=new(){Dock=DockStyle.Fill,ReadOnly=true,AccessibleName=I18n.Get("Observed counterpart fingerprint", "62091b1ed0e1")};
    private readonly TextBox receiveOwn=new(){Dock=DockStyle.Fill,ReadOnly=true,AccessibleName=I18n.Get("Receiver certificate fingerprint", "3f69472777db")};
    private readonly TextBox receivedPeer=new(){Dock=DockStyle.Fill,ReadOnly=true,AccessibleName=I18n.Get("Transmitter certificate fingerprint", "ae6abb15d03f")};
    private readonly TextBox directory=new(){Dock=DockStyle.Fill,ReadOnly=true,AccessibleName=I18n.Get("Receiving folders", "9840d0dec9d2")};
    private readonly TextBox lastLink=new(){Dock=DockStyle.Fill,ReadOnly=true,AccessibleName="Empfangener Link"};
    private readonly NumericUpDown minutes=new(){Minimum=1,Maximum=120,Value=10,Width=60,AccessibleName=I18n.Get("Reception time in minutes", "0c101cd69665")};
    private readonly NumericUpDown size=new(){Minimum=1,Maximum=131072,Value=1024,Width=90,AccessibleName=I18n.Get("Maximum reception in MiB", "628ec37fc9fb")};
    private readonly CheckBox discovery=new(){Text=I18n.Get("Visible to transmitters (UDP 5050)", "0d51e9069dac"),AutoSize=true,Checked=true};
    private readonly CheckBox sendBluetooth=new(){Text="Bluetooth Classic",AutoSize=true};
    private readonly CheckBox receiveBluetooth=new(){Text="Bluetooth Classic",AutoSize=true};
    private readonly CheckBox sendUpgrade=new(){Text=I18n.Get("Automatically switch to WLAN", "0f39912a8089"),AutoSize=true,Enabled=false};
    private readonly CheckBox receiveUpgrade=new(){Text=I18n.Get("Automatically switch to WLAN", "0f39912a8089"),AutoSize=true,Enabled=false};
    private readonly CheckBox sendResume=new(){Text=I18n.Get("Resume files after interruption", "f0e4815aa4f9"),AutoSize=true,AccessibleDescription=I18n.Get("Continuation with compatible multitunnelDL receivers and SHA-256 file identity.", "c14e18493d94")};
    private readonly CheckBox receiveResume=new(){Text=I18n.Get("Allow file continuation", "5f6f0c34b49e"),AutoSize=true,AccessibleDescription=I18n.Get("Only for confirmed offers from the same authenticated counterpart.", "1ae1f769b2a7")};
    private readonly TextBox sendUpgradePeer=new(){Width=190,PlaceholderText=I18n.Get("Wi-Fi receiver IP", "f2b0cafc30a2"),AccessibleName=I18n.Get("Released WLAN counterpart for sending", "fa15bbc4dfb9"),Enabled=false};
    private readonly TextBox receiveUpgradePeer=new(){Width=190,PlaceholderText=I18n.Get("WLAN transmitter IP", "fd35e2f1ca3d"),AccessibleName=I18n.Get("Released WLAN counterpart for reception", "da08bb32accf"),Enabled=false};
    private NearbyLanCandidate[] sendAlternatives=[],receiveAlternatives=[];
    private NearbyRecoveryPath[] sendRecovery=[],receiveRecovery=[];
    private readonly Button sendRecoveryButton=MainWindow.Button("Ersatzwege …"),receiveRecoveryButton=MainWindow.Button("Ersatzwege …");
    private WindowsDirectLease? upgradeLease;
    private readonly Label sendStatus=new(){Dock=DockStyle.Fill,AutoEllipsis=true,UseMnemonic=false,AccessibleName=I18n.Get("Send status", "277d393c9036")};
    private readonly Label receiveStatus=new(){Dock=DockStyle.Fill,AutoEllipsis=true,UseMnemonic=false,AccessibleName=I18n.Get("Receipt status", "ff9fdaba2da7")};
    private readonly Button start=MainWindow.Button(I18n.Get("Send files …", "c1a4f33f4ca3"),true),sendLink=MainWindow.Button(I18n.Get("Send link …", "8873dd36d751")),
        verify=MainWindow.Button(I18n.Get("Confirming the fingerprint …", "a422d77f0484")),cancel=MainWindow.Button(I18n.Get("Cancel", "f7ff1178af20")),
        listen=MainWindow.Button(I18n.Get("Open reception …", "246ac4938912"),true),stop=MainWindow.Button(I18n.Get("End of reception", "d272240e9dbb")),
        accept=MainWindow.Button(I18n.Get("Assuming …", "4cf9a2578e11"),true),decline=MainWindow.Button(I18n.Get("Decline", "7be75ced7162"));
    private readonly ProgressBar sent=new(){Dock=DockStyle.Fill,Maximum=1000,AccessibleName=I18n.Get("Transmitted bytes", "bf9957e9a38f")};
    private readonly ProgressBar received=new(){Dock=DockStyle.Fill,Maximum=1000,AccessibleName=I18n.Get("Received bytes", "6f03ba39f33b")};
    private readonly System.Windows.Forms.Timer timer=new(){Interval=300};
    private readonly CancellationTokenSource lifetime=new();
    private string? sendId,receiveId,offerId;
    private bool busy,closing,allowClose;
    internal CdpWindow(Engine engine,IEnumerable<string>? ids=null,WindowsDirectEndpoint? endpoint=null,int? peerPort=null)
    {
        this.engine=engine;
        ServicesWindow.Style(this,"Windows Nearby Sharing",new Size(1050,705));MinimumSize=new Size(710,530);
        FormBorderStyle=FormBorderStyle.Sizable;
        var tabs=new TabControl{Dock=DockStyle.Fill,AccessibleName="Windows Nearby Sharing"};
        var outgoing=new TabPage(I18n.Get("Send", "079bef4e232f"));var incoming=new TabPage(I18n.Get("Receive", "20f20868a0fe"));tabs.TabPages.AddRange([outgoing,incoming]);Controls.Add(tabs);
        var sendGrid=Grid(6);
        var update=Button(I18n.Get("Update the adapter", "fab154cbfe29"),Adapters);var find=MainWindow.Button(I18n.Get("Searching for equipment …", "f5b1259f1c4f"));
        Row(sendGrid,0,I18n.Get("Connection", "036781f17340"),Bar(sendAdapter,update,sendBluetooth));
        Row(sendGrid,1,I18n.Get("Peer", "6d1e0765218a"),Bar(receiver,sendPort,find));Row(sendGrid,2,I18n.Get("Device name", "a3865c570e51"),device);
        Row(sendGrid,3,I18n.Get("Expected consignee", "4a4fde772032"),sendPin);Row(sendGrid,4,I18n.Get("Observed", "e30aec34ad48"),peer);
        var sendRoutes=Button(I18n.Get("Other ways …", "be7310639181"),()=>{
            if(NearbyUpgradeChooser.Edit(this,engine,sendAlternatives,true,retain:RetainUpgrade) is {} paths)
            {sendAlternatives=paths;ReleaseUpgradeIfUnused();}
        });
        sendRoutes.Enabled=false;sendUpgrade.CheckedChanged+=(_,_)=>sendRoutes.Enabled=sendUpgrade.Checked;
        Row(sendGrid,5,"Verbindungswechsel",Bar(sendUpgrade,sendUpgradePeer,sendRoutes,sendResume,sendRecoveryButton));
        sendRecoveryButton.Click+=(_,_)=>Safe(()=>{
            if(NearbyRecoveryRoutesWindow.Edit(this,engine,sendRecovery,true,sendPort.Value>0?(int)sendPort.Value:5040) is {} paths)
            {sendRecovery=paths;ReleaseUpgradeIfUnused();}
        });
        sendResume.CheckedChanged+=(_,_)=>RefreshState();
        var sendButtons=Bar(Button(I18n.Get("Add files …", "a71730265cd2"),AddFiles),Button(I18n.Get("From download history …", "2d5c6a747ac5"),ChooseJobs),Button(I18n.Get("Remove selected", "6cf3c2bfc54c"),RemoveFiles),start,sendLink,verify,cancel,
            Button(I18n.Get("History …", "5fb2f7b7bbf3"),History));sendButtons.Dock=DockStyle.Top;
        var sendBottom=Grid(3);Row(sendBottom,0,I18n.Get("Own key", "45efb73619f0"),own);Row(sendBottom,1,I18n.Get("Progress", "abfc3f29bb60"),sent);Row(sendBottom,2,"Status",sendStatus);
        sendBottom.Dock=DockStyle.Bottom;outgoing.Controls.AddRange([files,sendBottom,sendButtons,sendGrid]);
        var receiveGrid=Grid(8);
        var pickSender=MainWindow.Button(I18n.Get("Bluetooth device …", "fa78cf307d13"));
        Row(receiveGrid,0,I18n.Get("Connection", "036781f17340"),Bar(receiveAdapter,receiveBluetooth));Row(receiveGrid,1,I18n.Get("Channel", "c299f9b85cb2"),Bar(sender,receivePort,pickSender));
        Row(receiveGrid,2,I18n.Get("Device name", "a3865c570e51"),receiveName);
        var choose=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=2,AutoSize=true};
        choose.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));choose.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        choose.Controls.Add(directory,0,0);choose.Controls.Add(Button(I18n.Get("Folder …", "779b440cbf2e"),ChooseDirectory),1,0);Row(receiveGrid,3,I18n.Get("Receiving folders", "9840d0dec9d2"),choose);
        Row(receiveGrid,4,I18n.Get("Receiving", "8e6e9ad4d24a"),Bar(minutes,new Label{Text=I18n.Get("Minutes", "135cc4d303fb"),AutoSize=true},size,new Label{Text="MiB",AutoSize=true},discovery));
        Row(receiveGrid,5,I18n.Get("Expected transmitter", "a3421c13410c"),receivePin);Row(receiveGrid,6,I18n.Get("Observed", "e30aec34ad48"),receivedPeer);
        var receiveRoutes=Button(I18n.Get("Other ways …", "be7310639181"),()=>{
            if(NearbyUpgradeChooser.Edit(this,engine,receiveAlternatives,true,retain:RetainUpgrade) is {} paths)
            {receiveAlternatives=paths;ReleaseUpgradeIfUnused();}
        });
        receiveRoutes.Enabled=false;receiveUpgrade.CheckedChanged+=(_,_)=>receiveRoutes.Enabled=receiveUpgrade.Checked;
        Row(receiveGrid,7,"Verbindungswechsel",Bar(receiveUpgrade,receiveUpgradePeer,receiveRoutes,receiveResume,receiveRecoveryButton));
        receiveRecoveryButton.Click+=(_,_)=>Safe(()=>{
            var current=engine.CdpReceiveCurrent();
            if(current.State is not ("idle" or "closed"))
            {
                MessageBox.Show(this,NearbyRecoveryRoutesWindow.Describe(current.Routes).Trim(),I18n.Get("Active TCP receiving paths", "9899fd38b752"));
                return;
            }
            if(NearbyRecoveryRoutesWindow.Edit(this,engine,receiveRecovery,true,receivePort.Value>0?(int)receivePort.Value:5040) is {} paths)
            {receiveRecovery=paths;ReleaseUpgradeIfUnused();}
        });
        receiveResume.CheckedChanged+=(_,_)=>RefreshState();
        var receiveActions=Bar(listen,stop,accept,decline,Button(I18n.Get("History …", "5fb2f7b7bbf3"),History));receiveActions.Dock=DockStyle.Top;
        var receiveBottom=Grid(4);Row(receiveBottom,0,I18n.Get("Own key", "45efb73619f0"),receiveOwn);Row(receiveBottom,1,"Empfangener Link",
            Bar(lastLink,Button(I18n.Get("Copy", "472050b730a6"),()=>{if(lastLink.Text.Length>0)Clipboard.SetText(lastLink.Text);})));
        lastLink.Dock=DockStyle.None;lastLink.Width=520;
        Row(receiveBottom,2,I18n.Get("Progress", "abfc3f29bb60"),received);Row(receiveBottom,3,"Status",receiveStatus);receiveBottom.Dock=DockStyle.Bottom;
        incoming.Controls.AddRange([offered,receiveBottom,receiveActions,receiveGrid]);
        find.Click+=async (_,_)=>await Run(Discover);
        pickSender.Click+=async (_,_)=>await Run(async ()=>
        {
            if(await WindowsDeviceList.PickBluetooth(engine,this,lifetime.Token) is {} selected){receiveBluetooth.Checked=true;sender.Text=selected;}
        });
        start.Click+=(_,_)=>Safe(()=>Start(null));sendLink.Click+=(_,_)=>Safe(()=>
        {if(DeviceSharingWindow.AskText(this,"Nearby Sharing · Link") is {} url)Start(url.Trim());});
        verify.Click+=(_,_)=>Safe(()=>
        {
            var view=engine.CdpCurrent();
            if(view.Id!=sendId || view.Fingerprint==null)return;
            if(MessageBox.Show(this,(I18n.Get("Confirm recipient address and SHA-256 fingerprint for this transmission?", "4f9dfcb02499") + "\n")+
                view.Peer+"\n"+view.Fingerprint,"Nearby Sharing",MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)==DialogResult.Yes)
                engine.VerifyCdp(new(view.Id!,view.Fingerprint,true));
        });
        cancel.Click+=(_,_)=>Safe(()=>{if(sendId!=null)engine.StopCdp(new(sendId,true));});
        listen.Click+=async (_,_)=>await Run(StartReceive);stop.Click+=async (_,_)=>await Run(StopReceive);
        accept.Click+=(_,_)=>Safe(()=>Decide(true));decline.Click+=(_,_)=>Safe(()=>Decide(false));
        receivePort.ValueChanged+=(_,_)=>{discovery.Enabled=!receiveBluetooth.Checked && receivePort.Value==5040;if(!discovery.Enabled)discovery.Checked=false;};
        sendBluetooth.CheckedChanged+=(_,_)=>{
            sendPort.Enabled=!sendBluetooth.Checked;sendUpgrade.Enabled=sendBluetooth.Checked;
            if(!sendBluetooth.Checked)sendUpgrade.Checked=false;
            sendAdapter.Enabled=!sendBluetooth.Checked || sendUpgrade.Checked;
            sendUpgradePeer.Enabled=sendBluetooth.Checked && sendUpgrade.Checked;
            receiver.PlaceholderText=sendBluetooth.Checked?I18n.Get("Bluetooth address", "a77fb62442d9"):I18n.Get("Recipient IP", "f5dfe7534c72");sendPin.Clear();};
        sendUpgrade.CheckedChanged+=(_,_)=>{
            sendAdapter.Enabled=!sendBluetooth.Checked || sendUpgrade.Checked;
            sendUpgradePeer.Enabled=sendBluetooth.Checked && sendUpgrade.Checked;
        };
        receiveBluetooth.CheckedChanged+=(_,_)=>{receivePort.Enabled=!receiveBluetooth.Checked;
            receiveUpgrade.Enabled=receiveBluetooth.Checked;
            if(!receiveBluetooth.Checked)receiveUpgrade.Checked=false;
            receiveAdapter.Enabled=!receiveBluetooth.Checked || receiveUpgrade.Checked;
            receiveUpgradePeer.Enabled=receiveBluetooth.Checked && receiveUpgrade.Checked;
            discovery.Enabled=!receiveBluetooth.Checked && receivePort.Value==5040;sender.PlaceholderText=receiveBluetooth.Checked?I18n.Get("Bluetooth address", "a77fb62442d9"):I18n.Get("Transmitter IP", "ba6eeb8e91b8");
            if(receiveBluetooth.Checked)discovery.Checked=false;receivePin.Clear();};
        receiveUpgrade.CheckedChanged+=(_,_)=>{
            receiveAdapter.Enabled=!receiveBluetooth.Checked || receiveUpgrade.Checked;
            receiveUpgradePeer.Enabled=receiveBluetooth.Checked && receiveUpgrade.Checked;
        };
        if(ids!=null)items.AddRange(ids.Distinct(StringComparer.Ordinal).Take(32));
        Adapters();if(endpoint!=null)
        {
            SetAdapter(sendAdapter,endpoint.AdapterId,endpoint.Adapter);SetAdapter(receiveAdapter,endpoint.AdapterId,endpoint.Adapter);
            receiver.Text=sender.Text=endpoint.Peer;
        }
        if(peerPort is >=1 and <=65535)sendPort.Value=peerPort.Value;
        RenderFiles();timer.Tick+=(_,_)=>RefreshState();timer.Start();RefreshState();
        FormClosing+=async (_,e)=>
        {
            if(allowClose)return;e.Cancel=true;if(closing)return;closing=true;timer.Stop();lifetime.Cancel();
            if(sendId!=null)engine.StopCdp(new(sendId,true));
            while(busy)await Task.Delay(50);
            try{await StopReceive();}catch(Exception error)when(error is not OutOfMemoryException){}
            allowClose=true;if(!IsDisposed)Close();
        };
        FormClosed+=(_,_)=>{upgradeLease?.Dispose();upgradeLease=null;timer.Dispose();lifetime.Dispose();};
    }
    private static ComboBox Adapter(string label)=>new(){Width=380,DropDownStyle=ComboBoxStyle.DropDownList,AccessibleName=label};
    private static NumericUpDown Port(string label)=>new(){Minimum=0,Maximum=65535,Value=5040,Width=80,AccessibleName=label};
    private static ListView FileList(string label)
    {
        var view=new ListView{Dock=DockStyle.Fill,View=View.Details,FullRowSelect=true,MultiSelect=true,AccessibleName=label};
        view.Columns.Add(I18n.Get("File or link", "bb0a8308fccc"),540);view.Columns.Add("Bytes",150);return view;
    }
    private static TableLayoutPanel Grid(int rows)
    {
        var grid=new TableLayoutPanel{Dock=DockStyle.Top,AutoSize=true,ColumnCount=2,RowCount=rows,Padding=new Padding(8)};
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,145));grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
        return grid;
    }
    private static void Row(TableLayoutPanel grid,int row,string name,Control input)=>ServicesWindow.Row(grid,name,input,row);
    private static FlowLayoutPanel Bar(params Control[] controls)
    {
        var panel=new FlowLayoutPanel{Dock=DockStyle.Fill,AutoSize=true,WrapContents=true};panel.Controls.AddRange(controls);return panel;
    }
    private Button Button(string title,Action callback)
    {var result=MainWindow.Button(title);result.Click+=(_,_)=>Safe(callback);return result;}
    private void Safe(Action action)
    {
        if(closing || LocalSessionGuard.Covered || LocalUsers.Locked)return;
        try{action();}
        catch(Exception error)when(error is not OutOfMemoryException)
        {MessageBox.Show(this,I18n.Display(error.Message),"Nearby Sharing",MessageBoxButtons.OK,MessageBoxIcon.Information);}
    }
    private async Task Run(Func<Task> callback)
    {
        if(busy || closing || LocalSessionGuard.Covered || LocalUsers.Locked)return;
        busy=true;try{await callback();}
        catch(Exception error)when(error is not OutOfMemoryException)
        {if(!IsDisposed && !closing)MessageBox.Show(this,I18n.Display(error.Message),"Nearby Sharing",MessageBoxButtons.OK,MessageBoxIcon.Information);}
        finally{busy=false;if(!closing)RefreshState();}
    }
    private static LocalLinkAdapter Selected(ComboBox box)=>(box.SelectedItem as AdapterChoice)?.Adapter??
        throw new FormatException(I18n.Get("Select an active local adapter.", "e206aec2c50e"));
    private static void SetAdapter(ComboBox box,string id,string address)
    {
        int index=box.Items.Cast<AdapterChoice>().ToList().FindIndex(item=>item.Adapter.Id==id && item.Adapter.Address==address);
        if(index>=0)box.SelectedIndex=index;
    }
    private void Adapters()
    {
        var choices=Engine.DeviceLinkAdapters();
        foreach(var box in new[]{sendAdapter,receiveAdapter})
        {
            var previous=(box.SelectedItem as AdapterChoice)?.Adapter;box.Items.Clear();
            foreach(var item in choices)box.Items.Add(new AdapterChoice(item));
            if(box.Items.Count>0)box.SelectedIndex=0;
            if(previous!=null)SetAdapter(box,previous.Id,previous.Address);
        }
    }
    private void RenderFiles()
    {
        files.Items.Clear();
        foreach(string path in paths)files.Items.Add(new ListViewItem([Path.GetFileName(path),new FileInfo(path).Length.ToString("N0")]){Tag=path});
        var jobs=engine.Snapshot().Jobs;
        foreach(string id in items)
        {
            var job=jobs.FirstOrDefault(item=>item.Id==id && item.Status=="Finished");
            if(job!=null)files.Items.Add(new ListViewItem([Path.GetFileName(job.File),job.Bytes.ToString("N0")]){Tag=id});
            else files.Items.Add(new ListViewItem([(I18n.Get("Library ·", "6764bd7f56c6") + " ")+id,""]){Tag=id});
        }
    }
    private void AddFiles()
    {
        using var dialog=new OpenFileDialog{Multiselect=true,Title=I18n.Get("Files for Nearby Sharing", "fff21ea99766")};
        if(dialog.ShowDialog(this)!=DialogResult.OK)return;
        foreach(string path in dialog.FileNames)
        {
            if(items.Count+paths.Count>=32)break;
            if(!paths.Contains(path,StringComparer.OrdinalIgnoreCase))paths.Add(path);
        }
        RenderFiles();
    }
    private void RemoveFiles()
    {
        foreach(var row in files.SelectedItems.Cast<ListViewItem>().ToArray())
            if(row.Tag is string value){paths.Remove(value);items.Remove(value);}
        RenderFiles();
    }
    private void ChooseJobs()
    {
        using var dialog=new Form();ServicesWindow.Style(dialog,I18n.Get("Select finished downloads", "e88a3baa9b14"),new Size(700,460));
        var list=new ListView{Dock=DockStyle.Fill,View=View.Details,CheckBoxes=true,AccessibleName=I18n.Get("Ready downloads", "acd8b0003f39")};
        list.Columns.Add(I18n.Get("File", "e9028a569297"),465);list.Columns.Add("Bytes",145);
        foreach(var job in engine.Snapshot().Jobs.Where(item=>item.Status=="Finished" && File.Exists(item.File)).Take(2000))
            list.Items.Add(new ListViewItem([Path.GetFileName(job.File),job.Bytes.ToString("N0")]){Tag=job.Id,Checked=items.Contains(job.Id)});
        var select=MainWindow.Button(I18n.Get("Apply", "936378b371b9"),true);select.Dock=DockStyle.Bottom;select.DialogResult=DialogResult.OK;
        dialog.Controls.AddRange([list,select]);dialog.AcceptButton=select;
        if(dialog.ShowDialog(this)==DialogResult.OK)
        {
            items.Clear();items.AddRange(list.CheckedItems.Cast<ListViewItem>().Select(row=>(string)row.Tag!).Take(32-paths.Count));RenderFiles();
        }
    }
    private async Task Discover()
    {
        if(sendBluetooth.Checked)
        {
            if(await WindowsDeviceList.PickBluetooth(engine,this,lifetime.Token) is {} bluetoothPeer){receiver.Text=bluetoothPeer;sendPin.Clear();}
            return;
        }
        var adapter=Selected(sendAdapter);
        if(MessageBox.Show(this,"Looking for nearby sharing devices on this IPv4 adapter for six seconds?","Nearby Sharing",
            MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
        var peers=await engine.DiscoverCdp(new(adapter.Address,adapter.Id,Confirm:true),lifetime.Token);
        if(closing)return;
        using var dialog=new Form();ServicesWindow.Style(dialog,I18n.Get("Windows near-range devices", "893bc3099404"),new Size(680,385));
        var list=new ListView{Dock=DockStyle.Fill,View=View.Details,FullRowSelect=true,MultiSelect=false,AccessibleName=I18n.Get("Visible Windows devices", "0acbd0a70fda")};
        list.Columns.Add("Name",260);list.Columns.Add(I18n.Get("Address", "79e5cf20de0b"),180);list.Columns.Add(I18n.Get("Device", "b32db78620d9"),160);
        foreach(var item in peers)list.Items.Add(new ListViewItem([item.Name,item.Address,item.DeviceType]){Tag=item});
        var apply=MainWindow.Button(I18n.Get("Select", "0bf1eddb22bf"),true);apply.Dock=DockStyle.Bottom;apply.DialogResult=DialogResult.OK;apply.Enabled=false;
        list.SelectedIndexChanged+=(_,_)=>apply.Enabled=list.SelectedItems.Count==1;
        dialog.Controls.AddRange([list,apply]);dialog.AcceptButton=apply;
        if(dialog.ShowDialog(this)==DialogResult.OK && list.SelectedItems.Count==1 && list.SelectedItems[0].Tag is CdpPeer selected)
        {receiver.Text=selected.Address;sendPort.Value=selected.Port;sendPin.Clear();}
    }
    private void RetainUpgrade(WindowsDirectLease lease)
    {upgradeLease?.Dispose();upgradeLease=lease;}
    private void ReleaseUpgradeIfUnused()
    {
        if(upgradeLease is not {} lease||sendAlternatives.Concat(receiveAlternatives).Any(path=>lease.Includes(path.Adapter,path.Peer,path.AdapterId))||
            sendRecovery.Concat(receiveRecovery).Any(path=>lease.Includes(path.Adapter,path.Peer,path.AdapterId)))return;
        if(SendingActive(engine.CdpCurrent().State)||
            engine.CdpReceiveCurrent().State is not ("idle" or "closed"))return;
        lease.Dispose();upgradeLease=null;
    }
    private void Start(string? url)
    {
        var adapter=sendBluetooth.Checked?null:Selected(sendAdapter);
        var upgradeAdapter=(sendAdapter.SelectedItem as AdapterChoice)?.Adapter;
        var request=new CdpSendRequest(adapter?.Address??"",receiver.Text.Trim(),(int)sendPort.Value,adapter?.Id,url==null?items.ToArray():null,
            url==null?paths.ToArray():null,url,device.Text,sendPin.Text,Bluetooth:sendBluetooth.Checked,
            Upgrade:sendBluetooth.Checked&&sendUpgrade.Checked?
                NearbyUpgradeChooser.Path(upgradeAdapter?.Address,sendUpgradePeer.Text.Trim(),upgradeAdapter?.Id,sendAlternatives):null,
            Resume:url==null && sendResume.Checked,RecoveryRoutes:url==null && sendResume.Checked?sendRecovery:null);
        var review=engine.PreviewCdp(request);
        string content=url!=null?url:string.Join("\n",review.Files.Select(file=>file.Name+" · "+file.Bytes.ToString("N0")+" B"));
        if(MessageBox.Show(this,$"An {review.Receiver}{(review.Bluetooth?(" " + I18n.Get("via Bluetooth", "02889c3f363f")):":"+review.Port)} Send?\n{content}"+
            NearbyUpgradeChooser.Describe(review.Upgrade)+(review.Resume?
                ("\n\n" + I18n.Get("If the connection is terminated, the same confirmed device may continue up to three times.", "809c764dcdf2")):"")+
            NearbyRecoveryRoutesWindow.Describe(review.RecoveryRoutes),"Nearby Sharing",
            MessageBoxButtons.OKCancel,MessageBoxIcon.Question)!=DialogResult.OK)return;
        sendId=engine.StartCdp(request with{Confirm=true,Revision=review.Revision}).Id;RefreshState();
    }
    private void ChooseDirectory()
    {
        using var dialog=new FolderBrowserDialog{ShowNewFolderButton=false,Description=I18n.Get("Select the existing receiving folder", "a02ca83207d9")};
        if(dialog.ShowDialog(this)==DialogResult.OK)directory.Text=dialog.SelectedPath;
    }
    private async Task StartReceive()
    {
        var adapter=receiveBluetooth.Checked?null:Selected(receiveAdapter);
        var upgradeAdapter=(receiveAdapter.SelectedItem as AdapterChoice)?.Adapter;
        var request=new CdpReceiveRequest(adapter?.Address??"",sender.Text.Trim(),directory.Text,(int)receivePort.Value,adapter?.Id,
            receiveName.Text,(int)minutes.Value,(long)size.Value*1024*1024,discovery.Checked,receivePin.Text,Bluetooth:receiveBluetooth.Checked,
            Upgrade:receiveBluetooth.Checked&&receiveUpgrade.Checked?
                NearbyUpgradeChooser.Path(upgradeAdapter?.Address,receiveUpgradePeer.Text.Trim(),upgradeAdapter?.Id,receiveAlternatives):null,
            Resume:receiveResume.Checked,RecoveryRoutes:receiveResume.Checked?receiveRecovery:null);
        var review=engine.PreviewCdpReceive(request);
        if(MessageBox.Show(this,$"{I18n.Get("Reception of", "7197d610b125")} {review.Sender} {I18n.Get("For", "cd23c4c603b3")} {review.Minutes} minutes?\nApprove each offer individually."+
            NearbyUpgradeChooser.Describe(review.Upgrade)+(review.Resume?
                ("\n\n" + I18n.Get("Continuation of an already confirmed file offer remains allowed within this session.", "bd69a658a28e")):"")+
            NearbyRecoveryRoutesWindow.Describe(review.RecoveryRoutes),
            "Nearby Sharing",MessageBoxButtons.OKCancel,MessageBoxIcon.Question)!=DialogResult.OK)return;
        receiveId=(await engine.StartCdpReceive(request with{Confirm=true,Revision=review.Revision},lifetime.Token)).Id;
    }
    private async Task StopReceive()
    {
        if(receiveId is {} active){await engine.StopCdpReceive(new(active,true),CancellationToken.None);receiveId=null;}
    }
    private void Decide(bool allowed)
    {
        var current=engine.CdpReceiveCurrent();if(current.Id!=receiveId || current.Offer is not {} offer)return;
        if(allowed && MessageBox.Show(this,(I18n.Get("Accept this station and the displayed offer?", "d80fc406e00f") + "\n")+offer.Sender+"\n"+offer.Fingerprint+
            (offer.Resumable?("\n\n" + I18n.Get("Allow continuation of the same offer identified by SHA-256.", "a93318ebe123")):""),
            "Nearby Sharing",MessageBoxButtons.OKCancel,MessageBoxIcon.Question)!=DialogResult.OK)return;
        engine.ApproveCdpReceive(new(current.Id!,offer.Id,offer.Revision,offer.Fingerprint,allowed,true));
    }
    private static bool SendingActive(string state)=>state is "preparing" or "connecting" or "awaiting-fingerprint" or
        "awaiting-receiver" or "sending" or "switching-transport" or "reconnecting";
    internal static string Describe(CdpSendStatus state)=>state.Issue??(state.State switch
    {
        "preparing"=>I18n.Get("Files are checked …", "e2b46427bc2a"),"connecting"=>I18n.Get("Connection is established …", "402a95217f0e"),"awaiting-fingerprint"=>I18n.Get("Confirming the receiver fingerprint", "b17a582deabd"),
        "reconnecting"=>I18n.Get("Confirmed connection will be rebuilt …", "43356838c5a5"),
        "switching-transport"=>I18n.Get("WiFi connection is negotiated …", "bf6c00426cbc"),
        "awaiting-receiver"=>I18n.Get("Waiting for the recipient to be accepted", "d173ba952da5"),"sending"=>$"{state.Bytes:N0} / {state.TotalBytes:N0} Bytes",
        "sent"=>I18n.Get("Transfer confirmed", "b008a60c8d08"),"rejected"=>I18n.Get("Recipients have refused", "2388f7dffb3a"),"cancelled"=>I18n.Get("Transfer ended", "56e7fb8db691"),_=>"Ready"
    });
    internal static string Describe(CdpReceiveStatus state)=>state.Issue??(state.State switch
    {
        "listening"=>state.Discovery=="bluetooth"?I18n.Get("Bluetooth reception open", "b0805992116d"):
            (I18n.Get("Reception open · Port", "b9147e3f11b7") + " ")+state.Port+(state.Discovery=="unavailable"?(" " + I18n.Get("· UDP visibility not available", "c8c0bcfb3afe")):""),
        "connecting"=>I18n.Get("The station is authenticated …", "869d5b7f11eb"),"approval"=>I18n.Get("Accept files or link?", "a3a584bce1a7"),
        "reconnecting"=>I18n.Get("Confirmed transmitter will be reconnected …", "106a4acdfe38"),
        "receiving"=>state.Bytes.ToString("N0")+(" " + I18n.Get("Bytes received", "bc5659ecb666")),"closed"=>I18n.Get("Reception ended", "57eaa9f1c8b6"),_=>"Ready"
    });
    private void RefreshState()
    {
        if(closing || IsDisposed)return;
        if(LocalSessionGuard.Covered || LocalUsers.Locked){Close();return;}
        try
        {
            var outgoing=engine.CdpCurrent();bool sending=SendingActive(outgoing.State);
            start.Enabled=sendLink.Enabled=!busy && !sending;verify.Enabled=outgoing.Id==sendId && outgoing.State=="awaiting-fingerprint";
            sendResume.Enabled=!sending;
            sendRecoveryButton.Enabled=!sending && sendResume.Checked;
            cancel.Enabled=outgoing.Id==sendId && sending;sendStatus.Text=Describe(outgoing)+(outgoing.Transport==null?"":" · "+outgoing.Transport)+
                (outgoing.Resumable?" · Fortsetzbar ("+outgoing.Reconnects+" Neuversuche)":"")+
                (outgoing.Route==null?"":" · "+outgoing.Route.Adapter+" → "+outgoing.Route.Peer);peer.Text=outgoing.Fingerprint??"";
            own.Text=outgoing.OwnFingerprint??"";sent.Value=outgoing.TotalBytes>0?(int)Math.Clamp(outgoing.Bytes*1000d/outgoing.TotalBytes,0,1000):
                outgoing.State=="sent"?1000:0;
            var incoming=engine.CdpReceiveCurrent();bool active=incoming.State is not ("idle" or "closed");
            if(!sending&&!active)ReleaseUpgradeIfUnused();
            listen.Enabled=!busy && !active;stop.Enabled=!busy && incoming.Id==receiveId && active;
            receiveResume.Enabled=!active;
            receiveRecoveryButton.Enabled=active?incoming.Routes is {Length:>0}:receiveResume.Checked;
            receiveRecoveryButton.Text=active?I18n.Get("Active TCP pathways …", "ee455a4c33d8"):"Ersatzwege …";
            receiveOwn.Text=incoming.Fingerprint??"";receiveStatus.Text=Describe(incoming)+(incoming.Transport==null?"":" · "+incoming.Transport)+
                (incoming.Resumable?" · Fortsetzbar ("+incoming.Reconnects+" Neuversuche)":"")+
                (incoming.Route==null?"":" · "+incoming.Route.Adapter+" → "+incoming.Route.Peer);lastLink.Text=incoming.LastLink??"";
            var offer=incoming.Id==receiveId?incoming.Offer:null;accept.Enabled=decline.Enabled=offer!=null;
            receivedPeer.Text=offer?.Fingerprint??"";
            if(offer?.Id!=offerId)
            {
                offerId=offer?.Id;offered.Items.Clear();
                if(offer!=null)
                {
                    foreach(var entry in offer.Files)offered.Items.Add(new ListViewItem([entry.Name,
                        entry.Bytes.ToString("N0")+(entry.ExpectedSha256==null?"":" · SHA-256")]));
                    if(offer.Link!=null)offered.Items.Add(new ListViewItem([offer.Link,"Link"]));
                }
            }
            received.Value=incoming.TotalBytes>0?(int)Math.Clamp(incoming.Bytes*1000d/incoming.TotalBytes,0,1000):
                incoming.Completed>0?1000:0;
        }
        catch(Exception error)when(error is not OutOfMemoryException){sendStatus.Text=I18n.Display(error.Message);}
    }
    private void History()
    {
        using var window=new Form();ServicesWindow.Style(window,I18n.Get("Nearby sharing history", "93c5e3ba1c4d"),new Size(800,420));
        var list=new ListView{Dock=DockStyle.Fill,View=View.Details,FullRowSelect=true,AccessibleName=I18n.Get("Nearby sharing history", "93c5e3ba1c4d")};
        list.Columns.Add(I18n.Get("Time", "74f24931f4dc"),155);list.Columns.Add(I18n.Get("Direction", "73ea47c950ba"),85);list.Columns.Add(I18n.Get("Peer", "6d1e0765218a"),185);list.Columns.Add("Status",110);list.Columns.Add(I18n.Get("Files", "09cce161bf4c"),90);
        foreach(var entry in engine.CdpHistory())
            list.Items.Add(new ListViewItem([entry.Finished.ToLocalTime().ToString("g"),entry.Direction=="send"?I18n.Get("Send", "079bef4e232f"):I18n.Get("Receiving", "8e6e9ad4d24a"),entry.Peer,
                entry.State+(entry.Reconnects>0?" · "+entry.Reconnects+" Neuversuche":""),entry.Link?"Link":entry.Files.Length.ToString()]));
        window.Controls.Add(list);window.ShowDialog(this);
    }
}
