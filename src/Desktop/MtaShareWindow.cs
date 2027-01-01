using MultiTunnelDL.Core;

internal sealed class MtaShareWindow:Form
{
    private sealed record AdapterChoice(LocalLinkAdapter Value)
    {public override string ToString()=>Value.Name+" · "+Value.Address;}
    private sealed record GroupChoice(PrivateWifiCard Card)
    {public override string ToString()=>Card.Name+(Card.Address==null?"":" · "+Card.Address);}
    private sealed record FileChoice(string? Id,string? Path,string Name,long Bytes);
    private readonly Engine engine;
    private readonly List<FileChoice> files=[];
    private readonly List<Control> editing=[];
    private readonly CancellationTokenSource closing=new();
    private readonly System.Windows.Forms.Timer timer=new(){Interval=400};
    private readonly ComboBox adapter=new(){Width=260,DropDownStyle=ComboBoxStyle.DropDownList,AccessibleName=I18n.Get("Local MTA adapter", "203e99ae4f6f")};
    private readonly TextBox peer=new(){Width=150,PlaceholderText=I18n.Get("Device IP", "2f7a6e8e721c"),AccessibleName=I18n.Get("MTA counterpart", "2972e5933eb5")};
    private readonly NumericUpDown port=new(){Width=75,Maximum=65535,AccessibleName="MTA-Port"};
    private readonly TextBox name=new(){Width=150,Text="MultiTunnelDL",MaxLength=60,AccessibleName=I18n.Get("Device name", "a3865c570e51")};
    private readonly TextBox bluetooth=new(){Width=150,PlaceholderText=I18n.Get("Bluetooth address", "a77fb62442d9"),AccessibleName=I18n.Get("MTA Bluetooth address", "ef0182bcd41d")};
    private readonly ComboBox type=new(){Width=90,DropDownStyle=ComboBoxStyle.DropDownList,AccessibleName="Bluetooth-Adresstyp"};
    private readonly CheckBox useBluetooth=new(){Text=I18n.Get("BLE connection setup", "bae0f4f5bbab"),AutoSize=true,AccessibleName=I18n.Get("Transmit BLE group information", "21b42556ff41")};
    private readonly CheckBox legacy=new(){Text=I18n.Get("Allow older unencrypted BLE devices", "4fbfe49981ac"),AutoSize=true};
    private readonly CheckBox autoGroup=new(){Text=I18n.Get("Create Private WLAN Group when sending", "bf677dcac3d1"),AutoSize=true,AccessibleDescription=I18n.Get("Windows must provide exactly one free WLAN card.", "2c57f8bbfc3a")};
    private readonly TextBox ssid=new(){Width=155,PlaceholderText=I18n.Get("WLAN group name", "f98a946907a2"),AccessibleName=I18n.Get("MTA-WLAN group name", "8bc9ad9b92a0")};
    private readonly TextBox password=new(){Width=160,UseSystemPasswordChar=true,PlaceholderText=I18n.Get("Group Password", "39c35a64e03d"),AccessibleName=I18n.Get("WLAN group password", "a6fe501421a3")};
    private readonly TextBox directory=new(){Dock=DockStyle.Fill,ReadOnly=true,AccessibleName=I18n.Get("MTA receiving folder", "86d27644ad7d")};
    private readonly NumericUpDown minutes=new(){Minimum=1,Maximum=120,Value=10,Width=65,AccessibleName=I18n.Get("Reception time in minutes", "0c101cd69665")};
    private readonly NumericUpDown maximum=new(){Minimum=1,Maximum=131072,Value=1024,Width=95,AccessibleName=I18n.Get("Reception limit in MiB", "ec8889fd5deb")};
    private readonly Label status=new(){Dock=DockStyle.Fill,AutoSize=true,UseMnemonic=false,AccessibleName=I18n.Get("MTA transmission status", "6d1b04b74667")};
    private readonly Label pairing=new(){Dock=DockStyle.Fill,AutoSize=true,UseMnemonic=false,AccessibleName=I18n.Get("Bluetooth connection status", "ff654517b2b7")};
    private readonly TextBox observed=new(){Dock=DockStyle.Fill,ReadOnly=true,AccessibleName=I18n.Get("MTA key fingerprint", "d70fc1b8896c")};
    private readonly ProgressBar progress=new(){Dock=DockStyle.Fill,Maximum=1000,AccessibleName=I18n.Get("MTA transmission progress", "bed15d370eb5")};
    private readonly ListView list=new(){Dock=DockStyle.Fill,View=View.Details,FullRowSelect=true,MultiSelect=true,AccessibleName=I18n.Get("MTA file selection", "b76438c9d4c2")};
    private readonly Button send=MainWindow.Button(I18n.Get("Send …", "fcc2a19a906f"),true),textSend=MainWindow.Button(I18n.Get("Send text …", "3c327ee6e467")),
        receive=MainWindow.Button(I18n.Get("Open reception …", "246ac4938912"),true),approve=MainWindow.Button(I18n.Get("Assuming …", "4cf9a2578e11"),true),reject=MainWindow.Button(I18n.Get("Decline", "7be75ced7162")),
        key=MainWindow.Button(I18n.Get("Confirming the keys …", "39a24ae05b80")),stop=MainWindow.Button(I18n.Get("Cancel", "f7ff1178af20")),bleReview=MainWindow.Button(I18n.Get("BLE test …", "da37462f460f")),
        pairStart=MainWindow.Button(I18n.Get("Open BLE reception …", "45b933ad492f")),pairStop=MainWindow.Button(I18n.Get("End BLE reception", "e2fb3c380a44")),
        pairCredentials=MainWindow.Button(I18n.Get("Display WLAN group data …", "8722ecdc9e7d")),joinGroup=MainWindow.Button(I18n.Get("Connecting the WLAN group …", "ba9ba05e2268"),true);
    private MtaBluetoothPeer? reviewed;
    private bool checking;

    internal MtaShareWindow(Engine engine,IEnumerable<string>? ids=null,BluetoothNearbyDevice? device=null)
    {
        this.engine=engine;
        ServicesWindow.Style(this,I18n.Get("Device release · OPPO / vivo / realme / OnePlus / Xiaomi", "27e213d39a70"),new Size(1030,680));
        MinimumSize=new Size(720,525);
        var root=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=1,RowCount=8,Padding=new Padding(10)};
        for(int i=0;i<8;i++)root.RowStyles.Add(new RowStyle(i==4?SizeType.Percent:SizeType.AutoSize,i==4?100:0));
        root.Controls.Add(Bar(adapter,peer,new Label{Text=I18n.Get("Port (0 = automatic when sending)", "f533be7f1b20"),AutoSize=true},port,name),0,0);
        type.Items.AddRange(["public","random"]);type.SelectedIndex=0;
        root.Controls.Add(Bar(bluetooth,type,useBluetooth,bleReview,pairStart,pairStop),0,1);
        root.Controls.Add(Bar(ssid,password,legacy,autoGroup,pairCredentials,joinGroup),0,2);
        root.Controls.Add(pairing,0,3);
        var tabs=new TabControl{Dock=DockStyle.Fill,AccessibleName=I18n.Get("Send and receive", "bb75e9366dfa")};
        var sending=new TabPage(I18n.Get("Send", "079bef4e232f"));var receiving=new TabPage(I18n.Get("Receive", "20f20868a0fe"));
        tabs.TabPages.AddRange([sending,receiving]);
        list.Columns.Add(I18n.Get("File", "e9028a569297"),400);list.Columns.Add(I18n.Get("Size", "aedc3f80989a"),130);list.Columns.Add(I18n.Get("Origin", "514fce97d257"),190);
        var add=MainWindow.Button(I18n.Get("Add files …", "a71730265cd2"));var jobs=MainWindow.Button(I18n.Get("Download history …", "63ccf3c0fda0"));var remove=MainWindow.Button(I18n.Get("Remove", "3828375a2d45"));
        var sendActions=Bar(add,jobs,remove,send,textSend);sendActions.Dock=DockStyle.Top;
        sending.Controls.Add(list);sending.Controls.Add(sendActions);
        var folder=new TableLayoutPanel{ColumnCount=2,Dock=DockStyle.Top,AutoSize=true};
        folder.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));folder.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        var choose=MainWindow.Button(I18n.Get("Receiving folder …", "2d9f2a3fe31c"));folder.Controls.Add(directory,0,0);folder.Controls.Add(choose,1,0);
        var receiveActions=Bar(minutes,new Label{Text=I18n.Get("Minutes", "135cc4d303fb"),AutoSize=true},maximum,new Label{Text=I18n.Get("MIB maximum", "eaa7567cc777"),AutoSize=true},receive,approve,reject);
        receiveActions.Dock=DockStyle.Top;
        receiving.Controls.Add(receiveActions);receiving.Controls.Add(folder);
        root.Controls.Add(tabs,0,4);root.Controls.Add(observed,0,5);root.Controls.Add(progress,0,6);
        var history=MainWindow.Button(I18n.Get("History …", "5fb2f7b7bbf3"));
        var bottom=new TableLayoutPanel{ColumnCount=2,Dock=DockStyle.Fill,AutoSize=true};
        bottom.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));bottom.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        bottom.Controls.Add(status,0,0);bottom.Controls.Add(Bar(key,stop,history),1,0);root.Controls.Add(bottom,0,7);
        Controls.Add(root);
        editing.AddRange([adapter,peer,port,name,bluetooth,type,useBluetooth,legacy,autoGroup,ssid,password,choose,minutes,maximum,add,jobs,remove]);
        foreach(var item in Engine.DeviceLinkAdapters().Where(item=>!item.Address.Contains(':')))adapter.Items.Add(new AdapterChoice(item));
        if(adapter.Items.Count>0)adapter.SelectedIndex=0;
        if(device!=null){bluetooth.Text=device.Address;type.SelectedItem=device.AddressType;useBluetooth.Checked=true;}
        AddJobs(ids??[]);RenderFiles();
        bluetooth.TextChanged+=(_,_)=>{reviewed=null;};type.SelectedIndexChanged+=(_,_)=>{reviewed=null;};
        bleReview.Click+=async(_,_)=>await ReviewBluetooth();
        autoGroup.CheckedChanged+=(_,_)=>{if(autoGroup.Checked)useBluetooth.Checked=true;RefreshStatus();};
        useBluetooth.CheckedChanged+=(_,_)=>{if(!useBluetooth.Checked)autoGroup.Checked=false;RefreshStatus();};
        pairStart.Click+=(_,_)=>Safe(StartPairing);pairStop.Click+=(_,_)=>Safe(()=>
        {var current=engine.MtaPairingCurrent();if(current.Id!=null)engine.StopMtaPairing(new(current.Id,true));});
        joinGroup.Click+=(_,_)=>Safe(StartGroupReceive);
        pairCredentials.Click+=(_,_)=>Safe(ShowCredentials);
        add.Click+=(_,_)=>Safe(AddFiles);jobs.Click+=(_,_)=>Safe(ChooseJobs);
        remove.Click+=(_,_)=>Safe(()=>
        {foreach(var item in list.SelectedItems.Cast<ListViewItem>().ToArray())if(item.Tag is FileChoice choice)files.Remove(choice);RenderFiles();});
        choose.Click+=(_,_)=>Safe(()=>{using var picker=new FolderBrowserDialog{ShowNewFolderButton=false};if(picker.ShowDialog(this)==DialogResult.OK)directory.Text=picker.SelectedPath;});
        send.Click+=(_,_)=>Safe(()=>StartSend(null));
        textSend.Click+=(_,_)=>Safe(()=>{var text=DeviceSharingWindow.AskText(this,I18n.Get("MTA message", "075374ac5dab"));if(text!=null)StartSend(text);});
        receive.Click+=(_,_)=>Safe(StartReceive);approve.Click+=(_,_)=>Safe(()=>Decide(true));reject.Click+=(_,_)=>Safe(()=>Decide(false));
        key.Click+=(_,_)=>Safe(ConfirmKey);stop.Click+=(_,_)=>Safe(()=>{var current=engine.MtaShareCurrent();if(current.Id!=null)engine.StopMtaShare(new(current.Id,true));});
        history.Click+=(_,_)=>Safe(History);
        timer.Tick+=(_,_)=>RefreshStatus();timer.Start();
        FormClosed+=(_,_)=>{timer.Stop();timer.Dispose();closing.Cancel();password.Clear();};
        RefreshStatus();
    }
    private static FlowLayoutPanel Bar(params Control[] controls)
    {
        var bar=new FlowLayoutPanel{Dock=DockStyle.Fill,AutoSize=true,WrapContents=true};bar.Controls.AddRange(controls);return bar;
    }
    private void Safe(Action action)
    {
        if(LocalUsers.Locked||LocalSessionGuard.Covered||IsDisposed)return;
        try{action();}
        catch(Exception error)when(error is not OutOfMemoryException)
        {MessageBox.Show(this,I18n.Display(error.Message),I18n.Get("MTA device release", "eba966bad581"),MessageBoxButtons.OK,MessageBoxIcon.Information);}
        RefreshStatus();
    }
    private bool Confirm(string message,string title)=>MessageBox.Show(this,message,title,MessageBoxButtons.YesNo,
        MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)==DialogResult.Yes;
    private LocalLinkAdapter Adapter()=>adapter.SelectedItem is AdapterChoice choice?choice.Value:throw new FormatException(I18n.Get("Select a local IPv4 adapter.", "9409647572ca"));
    private string BluetoothType()=>type.SelectedItem as string??throw new FormatException(I18n.Get("Select Bluetooth address type.", "1be8ba16eacd"));
    private async Task ReviewBluetooth()
    {
        if(checking||LocalUsers.Locked||LocalSessionGuard.Covered)return;
        if(!Confirm(I18n.Get("Read the status of the selected Bluetooth device?", "7068fde8c3db"),I18n.Get("Checking Bluetooth", "08ac77b71f3e")))return;
        checking=true;RefreshStatus();
        string address=bluetooth.Text.Trim(),addressType=BluetoothType();
        try
        {
            var result=await engine.ReviewMtaBluetooth(new(address,addressType,true),closing.Token);
            if(IsDisposed||LocalUsers.Locked||LocalSessionGuard.Covered)return;
            if(bluetooth.Text.Trim()!=address||BluetoothType()!=addressType)return;
            if(Confirm((I18n.Get("Bluetooth apparatus", "92e842311083") + " ")+result.Address+"\n"+(result.Fingerprint??I18n.Get("Older device without encryption", "a0b22338b477"))+("\n" + I18n.Get("Take over this device status?", "07b42d2811db")),I18n.Get("MTA device key", "c8ecc325787b")))
                reviewed=result;
        }
        catch(OperationCanceledException){}
        catch(Exception error)when(error is not OutOfMemoryException)
        {if(!IsDisposed)MessageBox.Show(this,I18n.Display(error.Message),I18n.Get("Checking Bluetooth", "08ac77b71f3e"),MessageBoxButtons.OK,MessageBoxIcon.Information);}
        finally{checking=false;if(!IsDisposed)RefreshStatus();}
    }
    private void StartPairing()
    {
        if(!Confirm(I18n.Get("Receive a connection offer from the selected Bluetooth device for 90 seconds?", "10929adaa356"),I18n.Get("Opening BLE reception", "9d303e7ecbd5")))return;
        engine.StartMtaPairing(new(bluetooth.Text.Trim(),BluetoothType(),90,legacy.Checked,true));
    }
    private void ShowCredentials()
    {
        var current=engine.MtaPairingCurrent();
        if(current.Id==null||current.State!="ready")return;
        var offer=engine.MtaPairingCredentials(current.Id);
        using var dialog=new Form();ServicesWindow.Style(dialog,I18n.Get("WLAN group of the transmitter", "2b111c540e67"),new Size(560,260));
        var fields=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=1,RowCount=5,Padding=new Padding(12)};
        var secret=new TextBox{Dock=DockStyle.Top,Text=offer.Password,ReadOnly=true,UseSystemPasswordChar=true,AccessibleName=I18n.Get("Received group password", "9d8e605c159e")};
        var reveal=new CheckBox{Text=I18n.Get("Showing the password", "dccd381767f2"),AutoSize=true};reveal.CheckedChanged+=(_,_)=>secret.UseSystemPasswordChar=!reveal.Checked;
        fields.Controls.Add(new Label{Text=(I18n.Get("Network:", "f2a8536c56ff") + " ")+offer.Ssid,Dock=DockStyle.Top,AutoSize=true,UseMnemonic=false});
        fields.Controls.Add(secret);fields.Controls.Add(reveal);
        fields.Controls.Add(new Label{Text=I18n.Get("After manual group connection, select the associated adapter and the IP of the transmitter.", "c7933c0ff8b8"),Dock=DockStyle.Top,AutoSize=true,MaximumSize=new Size(510,0)});
        var close=MainWindow.Button(I18n.Get("Close", "b808f6e97075"));close.DialogResult=DialogResult.OK;fields.Controls.Add(close);
        dialog.Controls.Add(fields);dialog.AcceptButton=close;dialog.ShowDialog(this);secret.Clear();
        if(current.Port>0)port.Value=current.Port;
    }
    private void AddJobs(IEnumerable<string> ids)
    {
        var wanted=ids.ToHashSet(StringComparer.Ordinal);
        foreach(var item in engine.Snapshot().Jobs.Where(item=>wanted.Contains(item.Id)&&item.Status=="Finished"&&File.Exists(item.File)))
        {
            if(files.Count>=32)break;
            if(files.Any(file=>file.Id==item.Id))continue;
            using var file=LocalShareFiles.Open(item.File);
            files.Add(new(item.Id,null,Path.GetFileName(file.Name),file.Length));
        }
    }
    private void AddFiles()
    {
        using var picker=new OpenFileDialog{Multiselect=true,CheckFileExists=true};
        if(picker.ShowDialog(this)!=DialogResult.OK)return;
        foreach(string path in picker.FileNames)
        {
            if(files.Count>=32)break;
            using var file=LocalShareFiles.Open(path);
            if(!files.Any(item=>string.Equals(item.Path,file.Name,StringComparison.OrdinalIgnoreCase)))
                files.Add(new(null,file.Name,Path.GetFileName(file.Name),file.Length));
        }
        RenderFiles();
    }
    private void ChooseJobs()
    {
        using var dialog=new Form();ServicesWindow.Style(dialog,I18n.Get("Finished files", "d7eb57fa436e"),new Size(690,460));
        var rows=new ListView{Dock=DockStyle.Fill,View=View.Details,CheckBoxes=true,FullRowSelect=true,AccessibleName=I18n.Get("Select finished downloads", "e88a3baa9b14")};
        rows.Columns.Add(I18n.Get("File", "e9028a569297"),420);rows.Columns.Add(I18n.Get("Size", "aedc3f80989a"),150);
        foreach(var item in engine.Snapshot().Jobs.Where(item=>item.Status=="Finished"&&File.Exists(item.File)).Take(2000))
            rows.Items.Add(new ListViewItem([Path.GetFileName(item.File),TheaterMediaOptionsWindow.Bytes(item.Bytes)]){Tag=item.Id});
        var apply=MainWindow.Button(I18n.Get("Apply", "936378b371b9"),true);apply.Dock=DockStyle.Bottom;apply.DialogResult=DialogResult.OK;
        dialog.Controls.AddRange([rows,apply]);dialog.AcceptButton=apply;
        if(dialog.ShowDialog(this)==DialogResult.OK)AddJobs(rows.CheckedItems.Cast<ListViewItem>().Select(row=>(string)row.Tag!));
        RenderFiles();
    }
    private void RenderFiles()
    {
        list.Items.Clear();
        foreach(var file in files)list.Items.Add(new ListViewItem([file.Name,TheaterMediaOptionsWindow.Bytes(file.Bytes),file.Id==null?I18n.Get("Local file", "1f4c4343d60b"):I18n.Get("Download history", "5b1d5fe428af")]){Tag=file});
    }
    private void StartSend(string? message)
    {
        if(autoGroup.Checked){StartGroupSend(message);return;}
        var chosen=Adapter();
        if(useBluetooth.Checked&&(reviewed==null||(!reviewed.Encrypted&&!legacy.Checked)))
            throw new FormatException(I18n.Get("Check and confirm the Bluetooth device key.", "80bc528873ed"));
        var request=new MtaSendRequest(chosen.Address,peer.Text.Trim(),(int)port.Value,
            message==null?files.Where(item=>item.Id!=null).Select(item=>item.Id!).ToArray():null,
            message==null?files.Where(item=>item.Path!=null).Select(item=>item.Path!).ToArray():null,message,name.Text,
            useBluetooth.Checked?reviewed!.Address:null,useBluetooth.Checked?reviewed!.AddressType:null,
            useBluetooth.Checked?reviewed!.Fingerprint:null,useBluetooth.Checked&&legacy.Checked,chosen.Id);
        var review=engine.PreviewMtaSend(request);
        if(!Confirm(review.Peer+"\n"+TheaterMediaOptionsWindow.Bytes(review.Bytes)+"\n"+string.Join("\n",review.Files!.Select(file=>file.Name)),I18n.Get("Confirm file sharing", "b130dafc4574")))return;
        try
        {
            engine.StartMtaSendLocal(request with{Revision=review.Revision,Confirm=true},useBluetooth.Checked?ssid.Text:null,
                useBluetooth.Checked?password.Text:null,useBluetooth.Checked?Engine.MtaAdapterMac(chosen.Address,chosen.Id):null);
        }
        finally{password.Clear();}
    }
    private void StartGroupSend(string? message)
    {
        if(reviewed==null||!reviewed.Encrypted&&!legacy.Checked)throw new FormatException(I18n.Get("Check and confirm the Bluetooth device key.", "80bc528873ed"));
        var cards=Engine.MtaGroupOwnerAdapters();
        using var dialog=new Form();ServicesWindow.Style(dialog,I18n.Get("Private MTA-WLAN group", "77a58f945408"),new Size(680,310));
        var choice=new ComboBox{DropDownStyle=ComboBoxStyle.DropDownList,Dock=DockStyle.Top,AccessibleName=I18n.Get("Free WLAN group adapter", "afd99146339f")};
        foreach(var card in cards.Where(item=>item.Ready))choice.Items.Add(new GroupChoice(card));
        if(choice.Items.Count>0)choice.SelectedIndex=0;
        var expected=new TextBox{Dock=DockStyle.Top,PlaceholderText=I18n.Get("Expected recipient IP (required for older BLE)", "68fb55a6a4ff"),AccessibleName=I18n.Get("Expected device IP", "adf8dd5d0ff6")};
        var duration=new NumericUpDown{Minimum=1,Maximum=240,Value=30,Width=90,AccessibleName=I18n.Get("Maximum release time in minutes", "3025380ac353")};
        var info=new Label{Dock=DockStyle.Fill,UseMnemonic=false,AutoEllipsis=true,
            Text=choice.Items.Count==0?string.Join("\r\n",cards.Select(card=>card.Name+" · "+card.Issue)):
                (I18n.Get("The new group has a random password, and the connection data is sent exclusively to the tested Bluetooth device.", "8bedfc66d201") + " ")+
                I18n.Get("Windows creates a local Wi-Fi Direct link; if you change the existing network connection, sharing ends.", "bd14f1bad95b")};
        if(string.IsNullOrWhiteSpace(info.Text))info.Text=I18n.Get("No clearly free physical Wi-Fi card available.", "12b960c03231");
        var apply=MainWindow.Button(I18n.Get("Apply", "936378b371b9"),true);apply.DialogResult=DialogResult.OK;apply.Enabled=choice.Items.Count>0;
        var cancel=MainWindow.Button(I18n.Get("Cancel", "f7ff1178af20"));cancel.DialogResult=DialogResult.Cancel;
        var actions=Bar(new Label{Text=I18n.Get("Duration in minutes", "56483823cc34"),AutoSize=true},duration,apply,cancel);actions.Dock=DockStyle.Bottom;
        dialog.Controls.AddRange([info,expected,choice,actions]);dialog.AcceptButton=apply;dialog.CancelButton=cancel;
        if(dialog.ShowDialog(this)!=DialogResult.OK||choice.SelectedItem is not GroupChoice selected)return;
        var request=new MtaGroupSendRequest(selected.Card.Id,reviewed.Address,reviewed.AddressType,reviewed.Fingerprint,legacy.Checked,
            expected.Text.Trim(),(int)port.Value,(int)duration.Value,
            message==null?files.Where(item=>item.Id!=null).Select(item=>item.Id!).ToArray():null,
            message==null?files.Where(item=>item.Path!=null).Select(item=>item.Path!).ToArray():null,message,name.Text);
        var preview=engine.PreviewMtaGroupSend(request);
        if(Confirm(preview.Adapter.Name+"\n"+preview.BluetoothAddress+"\n"+TheaterMediaOptionsWindow.Bytes(preview.Bytes)+"\n"+
            string.Join("\n",preview.Files.Select(file=>file.Name)),I18n.Get("Confirm WLAN group and file sharing", "fdc6b090e464")))
            engine.StartMtaGroupSend(request with{Revision=preview.Revision,Confirm=true});
    }
    private void StartGroupReceive()
    {
        var current=engine.MtaPairingCurrent();
        if(current.State!="ready"||current.Id==null)throw new IOException(I18n.Get("First, receive a Bluetooth connection offer.", "33e36418b1b8"));
        using var dialog=new Form();ServicesWindow.Style(dialog,I18n.Get("MTA · WLAN group", "1230095e5861"),new Size(650,340));
        var choices=new ComboBox{DropDownStyle=ComboBoxStyle.DropDownList,Dock=DockStyle.Top,AccessibleName=I18n.Get("Separate WLAN adapter", "4839e8f89933")};
        var cards=Engine.MtaGroupAdapters();
        foreach(var card in cards.Where(value=>value.Ready))choices.Items.Add(new GroupChoice(card));
        if(choices.Items.Count>0)choices.SelectedIndex=0;
        var description=new Label{Dock=DockStyle.Top,AutoSize=true,MaximumSize=new Size(600,0),
            Text=(I18n.Get("Group:", "b66d5d7c29b8") + " ")+current.Ssid+("\n" + I18n.Get("A free, separately prepared WLAN adapter is temporarily used.", "f357e1282cb6") + " ")+
                (I18n.Get("The adapter requires an already set up private IPv4 address without DHCP, gateway and DNS.", "ccfc83855c79") + " ")+
                (choices.Items.Count==0?"\n"+string.Join("\n",cards.Select(card=>card.Name+": "+card.Issue)):"")};
        var address=new TextBox{Dock=DockStyle.Top,Text=peer.Text,PlaceholderText=I18n.Get("IPv4 address of the transmitter", "92213051df76"),AccessibleName=I18n.Get("MTA transmitter address", "84bc38dc3294")};
        var ok=MainWindow.Button(I18n.Get("Check connection …", "7dd521cd4771"),true);ok.DialogResult=DialogResult.OK;ok.Enabled=choices.Items.Count>0;
        var cancel=MainWindow.Button(I18n.Get("Cancel", "f7ff1178af20"));cancel.DialogResult=DialogResult.Cancel;
        var actions=Bar(cancel,ok);actions.Dock=DockStyle.Bottom;dialog.Controls.AddRange([address,choices,description,actions]);dialog.CancelButton=cancel;
        if(dialog.ShowDialog(this)!=DialogResult.OK||choices.SelectedItem is not GroupChoice selected)return;
        var request=new MtaGroupReceiveRequest(current.Id,selected.Card.Id,address.Text.Trim(),directory.Text,(int)minutes.Value,(long)maximum.Value*1048576);
        var review=engine.PreviewMtaGroupReceive(request);
        if(Confirm(review.Ssid+"\n"+review.Adapter.Name+" · "+review.Adapter.Address+"\n"+review.Sender+":"+review.Port+"\n"+directory.Text,
            I18n.Get("Connect WLAN group for reception", "168f263584b1")))
            engine.StartMtaGroupReceive(request with{Revision=review.Revision,Confirm=true});
    }
    private void StartReceive()
    {
        var chosen=Adapter();var current=engine.MtaPairingCurrent();
        string? pairId=current.State=="ready"?current.Id:null;
        var request=new MtaReceiveRequest(chosen.Address,peer.Text.Trim(),(int)port.Value,directory.Text,(int)minutes.Value,
            (long)maximum.Value*1048576,PairingId:pairId,AdapterId:chosen.Id);
        var review=engine.PreviewMtaReceive(request);
        if(Confirm(review.Peer+":"+review.Port+"\n"+directory.Text+("\n" + I18n.Get("Not more than:", "c2ca7be053c6") + " ")+TheaterMediaOptionsWindow.Bytes(review.Bytes),I18n.Get("Open reception", "925721ed59a7")))
            engine.StartMtaReceive(request with{Revision=review.Revision,Confirm=true});
    }
    private void ConfirmKey()
    {
        var current=engine.MtaShareCurrent();
        if(current.Id!=null&&current.State=="awaiting-key"&&current.Fingerprint!=null&&
            Confirm(current.Peer+"\n"+current.Fingerprint+("\n" + I18n.Get("Confirm this device fingerprint?", "c65e51fb59e3")),I18n.Get("MTA device key", "c8ecc325787b")))
            engine.ConfirmMtaKey(new(current.Id,current.Fingerprint,true));
    }
    private void Decide(bool accept)
    {
        var current=engine.MtaShareCurrent();
        if(current.Id==null||current.Offer==null)return;
        var offer=current.Offer;
        if(accept&&!Confirm(offer.Name+" · "+offer.Sender+"\n"+offer.FileCount+(" " + I18n.Get("Files ·", "ecc4b8a1c48d") + " ")+TheaterMediaOptionsWindow.Bytes(offer.Bytes),
            I18n.Get("Accept file offer", "36a0125de1f1")))return;
        engine.ApproveMtaShare(new(current.Id,offer.Revision,accept,true));
    }
    internal static bool Active(string state)=>state is "starting-group" or "waiting-peer" or "joining-group" or "preparing" or "connecting" or "negotiating" or "awaiting-key" or "approval" or "listening" or
        "awaiting-recipient" or "sending" or "receiving" or "awaiting-acknowledgement";
    internal static string Describe(MtaShareStatus current)=>current.State switch
    {
        "starting-group"=>I18n.Get("WLAN group is created", "350084d0f2ac"),"waiting-peer"=>I18n.Get("Wait for the selected WLAN device", "406a24d3c1a0"),"joining-group"=>I18n.Get("WLAN group is connected", "056b81a0d254"),"preparing"=>I18n.Get("Checking files", "e46402077c6f"),"connecting"=>I18n.Get("Connecting devices", "27930156a93c"),"negotiating"=>I18n.Get("Connection set-up", "316a3be0a996"),"awaiting-key"=>I18n.Get("Checking the device keys", "61bdf7ad1189"),
        "approval"=>I18n.Get("Check the files for the", "1086daf06fd5"),"listening"=>I18n.Get("Wait for File Offer", "ee9ac48a0f06"),"awaiting-recipient"=>I18n.Get("Wait for recipients", "4351efeea83a"),"sending"=>I18n.Get("Send", "079bef4e232f"),"receiving"=>I18n.Get("Receive", "20f20868a0fe"),
        "awaiting-acknowledgement"=>I18n.Get("Wait for confirmation", "9c6ec7404106"),"acknowledged"=>I18n.Get("Consignee confirmed", "d7a9d9247d37"),"received"=>I18n.Get("Received files", "16c6b0b8a677"),
        "failed"=>I18n.Get("Transfer failed", "baf43a7c2313"),"partial"=>I18n.Get("Partial transfer", "a1a1f765da76"),"cancelled"=>"Canceled",_=>"Ready"
    };
    private void RefreshStatus()
    {
        if(IsDisposed||LocalUsers.Locked||LocalSessionGuard.Covered)return;
        var current=engine.MtaShareCurrent();var pair=engine.MtaPairingCurrent();
        bool active=Active(current.State);bool pairingActive=pair.State=="advertising";
        foreach(var control in editing)control.Enabled=!active&&!checking;
        ssid.Enabled=password.Enabled=!active&&!checking&&!autoGroup.Checked;
        send.Enabled=!active&&!checking&&files.Count>0;textSend.Enabled=!active&&!checking;
        receive.Enabled=!active&&!checking;stop.Enabled=active;key.Enabled=current.State=="awaiting-key";
        approve.Enabled=reject.Enabled=current.State=="approval";
        bleReview.Enabled=!active&&!checking&&!pairingActive;pairStart.Enabled=!active&&!checking&&!pairingActive;
        pairStop.Enabled=pairingActive||pair.State=="ready";pairCredentials.Enabled=joinGroup.Enabled=pair.State=="ready"&&!active&&!checking;
        observed.Text=current.Fingerprint??reviewed?.Fingerprint??"";
        pairing.Text=checking?I18n.Get("Bluetooth status is read", "945b7913f80e"):pair.State switch
        {
            "advertising"=>I18n.Get("Wait for Bluetooth connection offer", "ea608dcd5299"),"ready"=>(I18n.Get("WLAN group available ·", "af31e2019afd") + " ")+pair.Ssid+" · Port "+pair.Port,
            "expired"=>I18n.Get("Connection offer expired", "09e8cf234ca2"),"failed"=>pair.Issue??I18n.Get("Bluetooth reception failed", "e03cc796e2ab"),
            _=>reviewed!=null?(I18n.Get("Bluetooth tested ·", "3adf96bfee2b") + " ")+reviewed.Address:I18n.Get("Selecting an existing local direct connection", "31203a5fcab0")
        };
        progress.Value=current.TotalBytes>0?(int)Math.Clamp((double)current.Bytes/current.TotalBytes*1000,0,1000):0;
        status.Text=Describe(current)+(current.Transport==null?"":" · "+current.Transport)+(current.LocalAddress==null?"":" · "+current.LocalAddress)+(current.Port>0?" · Port "+current.Port:"")+(current.Total>0?" · "+current.Completed+"/"+current.Total:"")+
            (current.Offer==null?"":" · "+current.Offer.Name+" · "+TheaterMediaOptionsWindow.Bytes(current.Offer.Bytes))+
            (current.Issue==null?"":" · "+current.Issue);
    }
    private void History()
    {
        using var dialog=new Form();ServicesWindow.Style(dialog,I18n.Get("MTA course", "8c6090fa716b"),new Size(820,460));
        var rows=new ListView{Dock=DockStyle.Fill,View=View.Details,FullRowSelect=true,AccessibleName=I18n.Get("MTA transmission history", "522e079e3f9a")};
        rows.Columns.Add(I18n.Get("Time", "74f24931f4dc"),140);rows.Columns.Add(I18n.Get("Device", "b32db78620d9"),130);rows.Columns.Add("Status",185);rows.Columns.Add(I18n.Get("Files", "09cce161bf4c"),300);
        foreach(var item in engine.MtaShareHistory())
            rows.Items.Add(new ListViewItem([item.Finished.LocalDateTime.ToString("g"),item.Peer,Describe(new(State:item.State)),
                string.Join(" · ",item.Files.Select(file=>file.Name))]));
        var close=MainWindow.Button(I18n.Get("Close", "b808f6e97075"));close.DialogResult=DialogResult.Cancel;close.Dock=DockStyle.Bottom;
        dialog.Controls.AddRange([rows,close]);dialog.CancelButton=close;dialog.ShowDialog(this);
    }
}
