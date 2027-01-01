using MultiTunnelDL.Core;

internal sealed class AirDropWindow:Form
{
    private sealed record AdapterChoice(LocalLinkAdapter Adapter)
    {
        public override string ToString()=>Adapter.Name+" · "+Adapter.Address+(Adapter.NativeAwdl?" · AWDL":
            Adapter.WirelessDirect?(" " + I18n.Get("· Directly", "2cf4160668be")):"");
    }
    private sealed record Candidate(string? Id,string? Path,string Name,long Bytes,bool Folder=false,string? Link=null);
    private readonly Engine engine;
    private readonly CancellationTokenSource lifetime=new();
    private readonly System.Windows.Forms.Timer timer=new(){Interval=250};
    private readonly List<Candidate> selected=[];
    private readonly ComboBox sendAdapter=new(){Dock=DockStyle.Fill,DropDownStyle=ComboBoxStyle.DropDownList,AccessibleName="AirDrop-Sendeadapter"};
    private readonly ComboBox receiveAdapter=new(){Dock=DockStyle.Fill,DropDownStyle=ComboBoxStyle.DropDownList,AccessibleName="AirDrop-Empfangsadapter"};
    private readonly TextBox receiver=new(){Width=235,AccessibleName=I18n.Get("AirDrop Item", "53651a8711e2"),PlaceholderText=I18n.Get("fe80:...% interface", "ee1a54fd9461")};
    private readonly NumericUpDown port=new(){Width=85,Minimum=1,Maximum=65535,Value=8770,AccessibleName=I18n.Get("AirDrop receiver port", "512ce50f31dd")};
    private readonly TextBox name=new(){Width=180,Text="MultiTunnelDL",MaxLength=60,AccessibleName=I18n.Get("Own AirDrop device name", "19c3c2d0be75")};
    private readonly TextBox fingerprint=new(){Dock=DockStyle.Fill,ReadOnly=true,AccessibleName=I18n.Get("Tested receiver fingerprint", "c648cc291d75")};
    private readonly CheckBox sendLan=new(){Text=I18n.Get("LAN compatible mode", "98e7a770331a"),AutoSize=true};
    private readonly CheckBox wakeBluetooth=new(){Text=I18n.Get("Bluetooth wake-up", "34134de10cfd"),Checked=true,AutoSize=true};
    private readonly ComboBox format=new(){DropDownStyle=ComboBoxStyle.DropDownList,Width=150,AccessibleName="AirDrop-Archivformat"};
    private readonly ComboBox framing=new(){DropDownStyle=ComboBoxStyle.DropDownList,Width=160,AccessibleName=I18n.Get("AirDrop HTTP rimming", "f2b50d1ba465")};
    private readonly ListView files=List(I18n.Get("AirDrop files and links", "ee62b3ef9741"));
    private readonly Button discover=MainWindow.Button(I18n.Get("Searching for equipment …", "f5b1259f1c4f")),inspect=MainWindow.Button(I18n.Get("Test equipment …", "bcb184629c7b")),
        send=MainWindow.Button(I18n.Get("Send …", "fcc2a19a906f"),true),stopSend=MainWindow.Button(I18n.Get("Cancel", "f7ff1178af20"));
    private readonly Label sendInfo=new(){Dock=DockStyle.Fill,AutoEllipsis=true,UseMnemonic=false,AccessibleName=I18n.Get("AirDrop broadcast status", "e0383174bf56")};
    private readonly ProgressBar sendProgress=new(){Dock=DockStyle.Fill,Maximum=1000,AccessibleName=I18n.Get("AirDrop broadcast progress", "c13889625ccc")};
    private readonly TextBox sender=new(){Width=235,PlaceholderText=I18n.Get("Optional: individual transmitters", "152c795fa817"),AccessibleName=I18n.Get("Approved AirDrop transmitter address", "61332aa7bcbe")};
    private readonly NumericUpDown receivePort=new(){Width=85,Minimum=0,Maximum=65535,Value=8770,AccessibleName=I18n.Get("AirDrop reception port (0 automatically)", "f051489096a0")};
    private readonly TextBox receiveName=new(){Width=180,Text="MultiTunnelDL",MaxLength=60,AccessibleName=I18n.Get("AirDrop Receiving Name", "8bd916ad5a90")};
    private readonly TextBox folder=new(){Dock=DockStyle.Fill,ReadOnly=true,AccessibleName=I18n.Get("AirDrop reception folder", "382d872d1310")};
    private readonly TextBox senderFingerprint=new(){Dock=DockStyle.Fill,PlaceholderText="Optional: SHA-256",AccessibleName=I18n.Get("Trustworthy transmitter fingerprint", "4e0c2501733b")};
    private readonly CheckBox advertise=new(){Text=I18n.Get("Visible via AirDrop service announcement", "f1a919ff0930"),AutoSize=true,Checked=true};
    private readonly CheckBox receiveLan=new(){Text=I18n.Get("LAN compatible mode", "98e7a770331a"),AutoSize=true};
    private readonly CheckBox sendApple=new(){Text=I18n.Get("Own Apple identity", "4957599f51b9"),AutoSize=true};
    private readonly CheckBox receiveApple=new(){Text=I18n.Get("Own Apple identity", "4957599f51b9"),AutoSize=true};
    private readonly CheckBox contactsOnly=new(){Text=I18n.Get("Only contacts", "d6c18b3fd18f"),AutoSize=true};
    private readonly NumericUpDown minutes=new(){Width=65,Minimum=1,Maximum=120,Value=10,AccessibleName=I18n.Get("Reception time in minutes", "0c101cd69665")};
    private readonly NumericUpDown limit=new(){Width=100,Minimum=1,Maximum=131072,Value=1024,AccessibleName=I18n.Get("Reception limit in MiB", "ec8889fd5deb")};
    private readonly TextBox session=new(){Dock=DockStyle.Fill,Multiline=true,ReadOnly=true,AccessibleName=I18n.Get("AirDrop session and certificate", "9e34a26f3d6f")};
    private readonly ListView offered=List(I18n.Get("Current AirDrop offer", "ac982f7d8cc2"));
    private readonly TextBox receivedLinks=new(){Dock=DockStyle.Fill,Multiline=true,ReadOnly=true,ScrollBars=ScrollBars.Vertical,
        AccessibleName=I18n.Get("Accepted AirDrop Links", "3ccb6a5061dc")};
    private readonly Panel linksPanel=new(){Dock=DockStyle.Bottom,Height=115,Padding=new Padding(8),Visible=false};
    private readonly Button startReceive=MainWindow.Button(I18n.Get("Open reception …", "246ac4938912"),true),stopReceive=MainWindow.Button(I18n.Get("End of reception", "d272240e9dbb")),
        accept=MainWindow.Button(I18n.Get("Acceptance", "3d9ac3f1c8e7"),true),reject=MainWindow.Button(I18n.Get("Decline", "7be75ced7162"));
    private readonly Label receiveInfo=new(){Dock=DockStyle.Fill,AutoEllipsis=true,UseMnemonic=false,AccessibleName=I18n.Get("AirDrop Reception Status", "5acbca75cda9")};
    private readonly ProgressBar receiveProgress=new(){Dock=DockStyle.Fill,Maximum=1000,AccessibleName=I18n.Get("AirDrop reception progress", "1623d1c58a20")};
    private readonly List<Control> sendOptions=[],receiveOptions=[];
    private AirDropPeer? reviewedPeer;
    private string? displayedOffer,ownedReceiveId;
    private bool busy,closing,allowClose;

    internal AirDropWindow(Engine engine,IEnumerable<string>? ids=null,PrivateMediaDiscovered? discovered=null,bool allowLan=false,string? initialPath=null)
    {
        this.engine=engine;
        ServicesWindow.Style(this,I18n.Get("AirDrop · Device release", "e9539ee71a11"),new Size(1040,720));
        FormBorderStyle=FormBorderStyle.Sizable;MinimumSize=new Size(720,500);
        var tabs=new TabControl{Dock=DockStyle.Fill,AccessibleName="AirDrop"};
        var sendPage=new TabPage(I18n.Get("Send", "079bef4e232f"));var receivePage=new TabPage(I18n.Get("Receive", "20f20868a0fe"));
        tabs.TabPages.AddRange([sendPage,receivePage]);Controls.Add(tabs);
        format.Items.AddRange([I18n.Get("Automatic", "4c2a3993c15d"),"DVZip","Gzip / CPIO"]);format.SelectedIndex=0;
        framing.Items.AddRange([I18n.Get("Automatic", "4c2a3993c15d"),I18n.Get("Length (DVZip)", "8a351fe49713"),"Chunked"]);framing.SelectedIndex=0;
        var sendTop=FormGrid(6);
        var refresh=Command(I18n.Get("Update the adapter", "fab154cbfe29"),RefreshAdapters);
        var sendChoice=new TableLayoutPanel{Dock=DockStyle.Fill,AutoSize=true,ColumnCount=2};
        sendChoice.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));sendChoice.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        sendChoice.Controls.Add(sendAdapter,0,0);sendChoice.Controls.Add(refresh,1,0);
        ServicesWindow.Row(sendTop,"Netzwerkschnittstelle",sendChoice,0);
        var addresses=Bar(DockStyle.Fill);addresses.Controls.AddRange([receiver,port,inspect,discover]);
        ServicesWindow.Row(sendTop,I18n.Get("Peer", "6d1e0765218a"),addresses,1);
        ServicesWindow.Row(sendTop,I18n.Get("TLS fingerprint", "d8e363a56ae1"),fingerprint,2);
        var identity=Bar(DockStyle.Fill);identity.Controls.AddRange([name,sendLan,wakeBluetooth,sendApple]);
        ServicesWindow.Row(sendTop,I18n.Get("Device name", "a3865c570e51"),identity,3);
        var encoding=Bar(DockStyle.Fill);encoding.Controls.AddRange([format,framing]);
        ServicesWindow.Row(sendTop,I18n.Get("Transmission format", "39adf55a1c47"),encoding,4);
        var hint=new Label{Text=(I18n.Get("Native AirDrop detection requires an available AWDL radio interface.", "ea0b0a39aa96") + " ")+
            I18n.Get("LAN-compatible devices can be connected via a known address.", "4663d65e61bc"),AutoSize=true,UseMnemonic=false,
            MaximumSize=new Size(760,0),AccessibleName=I18n.Get("AirDrop Connection Requirements", "3c56b2126d54")};
        ServicesWindow.Row(sendTop,I18n.Get("Connection", "036781f17340"),hint,5);
        var actions=Bar(DockStyle.Top);
        sendOptions.AddRange([sendAdapter,receiver,port,name,sendLan,wakeBluetooth,sendApple,format,framing,refresh,discover,inspect]);
        foreach(var button in new[]{
            Command(I18n.Get("Add files …", "a71730265cd2"),ChooseFiles),Command(I18n.Get("Add folders …", "7a77602d30ee"),ChooseFolder),
            Command(I18n.Get("From download history …", "2d5c6a747ac5"),ChooseJobs),Command(I18n.Get("Add links …", "f916d2718fd5"),ChooseLinks),
            Command(I18n.Get("Remove selected", "6cf3c2bfc54c"),()=>{foreach(var row in files.SelectedItems.Cast<ListViewItem>().ToArray())
                if(row.Tag is Candidate item)selected.Remove(item);RenderFiles();})})
        {actions.Controls.Add(button);sendOptions.Add(button);}
        actions.Controls.AddRange([send,stopSend,Command(I18n.Get("Testing the radio adapter …", "b6112c0f8c7b"),Radio),Command(I18n.Get("Identity and contacts …", "4d3972c5d5c0"),Identity),Command(I18n.Get("History …", "5fb2f7b7bbf3"),History)]);
        Columns(files);
        var sendBottom=StatusPanel(sendInfo,sendProgress);
        sendPage.Controls.AddRange([files,sendBottom,actions,sendTop]);
        sendAdapter.SelectedIndexChanged+=(_,_)=>ClearPeer();
        receiver.TextChanged+=(_,_)=>ClearPeer();port.ValueChanged+=(_,_)=>ClearPeer();
        sendLan.CheckedChanged+=(_,_)=>RefreshAdapters();receiveLan.CheckedChanged+=(_,_)=>RefreshAdapters();
        sendApple.CheckedChanged+=(_,_)=>ClearPeer();
        contactsOnly.CheckedChanged+=(_,_)=>{if(contactsOnly.Checked)receiveApple.Checked=true;};
        receiveApple.CheckedChanged+=(_,_)=>{if(!receiveApple.Checked)contactsOnly.Checked=false;};

        var receiveTop=FormGrid(6);
        ServicesWindow.Row(receiveTop,"Netzwerkschnittstelle",receiveAdapter,0);
        var receiveAddress=Bar(DockStyle.Fill);receiveAddress.Controls.AddRange([sender,receivePort,receiveName]);
        ServicesWindow.Row(receiveTop,I18n.Get("Transmitter, port, name", "ee05484b5ff3"),receiveAddress,1);
        var folderChoice=new TableLayoutPanel{Dock=DockStyle.Fill,AutoSize=true,ColumnCount=2};
        folderChoice.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));folderChoice.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        var browse=Command(I18n.Get("Folder …", "779b440cbf2e"),()=>{using var picker=new FolderBrowserDialog{SelectedPath=folder.Text,ShowNewFolderButton=false};
            if(picker.ShowDialog(this)==DialogResult.OK)folder.Text=picker.SelectedPath;});
        folderChoice.Controls.Add(folder,0,0);folderChoice.Controls.Add(browse,1,0);
        ServicesWindow.Row(receiveTop,I18n.Get("Receiving folders", "9840d0dec9d2"),folderChoice,2);
        ServicesWindow.Row(receiveTop,I18n.Get("Transmitter certificate", "3c46782b0d11"),senderFingerprint,3);
        var limits=Bar(DockStyle.Fill);limits.Controls.AddRange([minutes,new Label{Text=I18n.Get("Minutes", "135cc4d303fb"),AutoSize=true},
            limit,new Label{Text="MiB",AutoSize=true},advertise,receiveLan,receiveApple,contactsOnly]);
        ServicesWindow.Row(receiveTop,I18n.Get("Duration and release", "0241c7e71c90"),limits,4);
        session.Height=66;ServicesWindow.Row(receiveTop,I18n.Get("Session data", "8dc82d23e18b"),session,5);
        folder.Text=engine.Snapshot().Settings.Folder;
        receiveOptions.AddRange([receiveAdapter,sender,receivePort,receiveName,folder,browse,senderFingerprint,minutes,limit,advertise,receiveLan,receiveApple,contactsOnly]);
        var receiveActions=Bar(DockStyle.Top);receiveActions.Controls.AddRange([startReceive,stopReceive,accept,reject,Command(I18n.Get("Identity and contacts …", "4d3972c5d5c0"),Identity)]);
        Columns(offered);
        var copy=Command(I18n.Get("Copying links", "2140ce18cbcf"),()=>{if(receivedLinks.Text.Length>0)Clipboard.SetText(receivedLinks.Text);});
        copy.Dock=DockStyle.Bottom;linksPanel.Controls.AddRange([receivedLinks,copy]);
        receivePage.Controls.AddRange([offered,linksPanel,StatusPanel(receiveInfo,receiveProgress),receiveActions,receiveTop]);
        discover.Click+=async (_,_)=>await Run(Discover);
        inspect.Click+=async (_,_)=>await Run(Inspect);
        send.Click+=(_,_)=>Safe(Send);
        stopSend.Click+=(_,_)=>Safe(()=>{var status=engine.AirDropCurrent();if(status.Id!=null)engine.StopAirDrop(new(status.Id,true));});
        startReceive.Click+=async (_,_)=>await Run(StartReceive);
        stopReceive.Click+=async (_,_)=>await Run(StopReceive);
        accept.Click+=(_,_)=>Safe(()=>Decide(true));reject.Click+=(_,_)=>Safe(()=>Decide(false));
        timer.Tick+=(_,_)=>RefreshStatus();
        FormClosing+=async (_,args)=>
        {
            if(allowClose)return;
            if(ownedReceiveId==null){allowClose=true;lifetime.Cancel();return;}
            if(!LocalSessionGuard.Covered && !LocalUsers.Locked && MessageBox.Show(this,"End the visible AirDrop reception session?",
                "AirDrop",MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)
            {args.Cancel=true;return;}
            args.Cancel=true;
            if(closing)return;closing=true;
            try{await engine.StopAirDropReceive(new(ownedReceiveId,true),CancellationToken.None);}
            catch(Exception error)when(error is not OutOfMemoryException){}
            finally{ownedReceiveId=null;allowClose=true;lifetime.Cancel();Close();}
        };
        FormClosed+=(_,_)=>{timer.Stop();timer.Dispose();lifetime.Dispose();};
        RefreshAdapters();
        if(discovered!=null)
        {
            sendLan.Checked=allowLan;
            for(int i=0;i<sendAdapter.Items.Count;i++)
                if(sendAdapter.Items[i] is AdapterChoice choice&&choice.Adapter.Id==discovered.AdapterId&&choice.Adapter.Address==discovered.Adapter)
                {sendAdapter.SelectedIndex=i;break;}
            receiver.Text=discovered.Peer;
            if(discovered.Port is >=1 and <=65535)port.Value=discovered.Port;
        }
        if(ids!=null)AddJobs(ids);
        if(initialPath!=null)
        {
            using var file=LocalShareFiles.Open(initialPath);
            selected.Add(new(null,file.Name,Path.GetFileName(file.Name),file.Length));
        }
        RenderFiles();timer.Start();RefreshStatus();
    }
    private static ListView List(string label)=>new(){Dock=DockStyle.Fill,View=View.Details,FullRowSelect=true,AccessibleName=label};
    private static void Columns(ListView list)
    {list.Columns.Add(I18n.Get("Name/path", "315536ca1c77"),565);list.Columns.Add(I18n.Get("Size", "aedc3f80989a"),130);list.Columns.Add(I18n.Get("Type", "1b024183cb33"),180);}
    private static FlowLayoutPanel Bar(DockStyle dock)=>new(){Dock=dock,AutoSize=true,WrapContents=true,Padding=new Padding(5)};
    private static TableLayoutPanel FormGrid(int rows)
    {
        var grid=new TableLayoutPanel{Dock=DockStyle.Top,AutoSize=true,ColumnCount=2,RowCount=rows,Padding=new Padding(8)};
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,165));grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
        for(int i=0;i<rows;i++)grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));return grid;
    }
    private static Control StatusPanel(Label status,ProgressBar bar)
    {
        var panel=new TableLayoutPanel{Dock=DockStyle.Bottom,Height=62,ColumnCount=1,RowCount=2,Padding=new Padding(8)};
        panel.RowStyles.Add(new RowStyle(SizeType.Absolute,23));panel.RowStyles.Add(new RowStyle(SizeType.Percent,100));
        panel.Controls.Add(bar,0,0);panel.Controls.Add(status,0,1);return panel;
    }
    private Button Command(string title,Action action)
    {
        var button=MainWindow.Button(title);button.Click+=(_,_)=>Safe(action);return button;
    }
    private void Safe(Action action)
    {
        if(busy || closing || LocalSessionGuard.Covered || LocalUsers.Locked)return;
        try{action();}
        catch(Exception error)when(error is not OutOfMemoryException)
        {MessageBox.Show(this,I18n.Display(error.Message),"AirDrop",MessageBoxButtons.OK,MessageBoxIcon.Information);}
        RefreshStatus();
    }
    private async Task Run(Func<Task> action)
    {
        if(busy || closing || LocalSessionGuard.Covered || LocalUsers.Locked)return;
        busy=true;RefreshStatus();
        try{await action();}
        catch(OperationCanceledException){}
        catch(Exception error)when(error is not OutOfMemoryException)
        {if(!IsDisposed)MessageBox.Show(this,I18n.Display(error.Message),"AirDrop",MessageBoxButtons.OK,MessageBoxIcon.Information);}
        finally{busy=false;if(!IsDisposed)RefreshStatus();}
    }
    private void RefreshAdapters()
    {
        var adapters=Engine.DeviceLinkAdapters();
        foreach(var combo in new[]{sendAdapter,receiveAdapter})
        {
            var previous=(combo.SelectedItem as AdapterChoice)?.Adapter;
            combo.Items.Clear();
            bool lan=combo==sendAdapter?sendLan.Checked:receiveLan.Checked;
            foreach(var adapter in adapters.Where(adapter=>lan||adapter.NativeAwdl))combo.Items.Add(new AdapterChoice(adapter));
            var match=combo.Items.Cast<AdapterChoice>().FirstOrDefault(choice=>previous!=null &&
                    (lan || choice.Adapter.NativeAwdl) && choice.Adapter.Id==previous.Id && choice.Adapter.Address==previous.Address)
                ??combo.Items.Cast<AdapterChoice>().FirstOrDefault(choice=>choice.Adapter.NativeAwdl);
            if(match==null && lan)match=combo.Items.Cast<AdapterChoice>().FirstOrDefault();
            if(match!=null)combo.SelectedItem=match;
        }
        ClearPeer();
    }
    private static LocalLinkAdapter Selected(ComboBox box)=>(box.SelectedItem as AdapterChoice)?.Adapter??
        throw new FormatException(I18n.Get("Select a local network interface.", "b551a8b07a4f"));
    private void ClearPeer(){reviewedPeer=null;fingerprint.Clear();}
    private async Task Discover()
    {
        var adapter=Selected(sendAdapter);
        if(MessageBox.Show(this,I18n.Get("Search for AirDrop devices for ten seconds on the selected interface?", "04195e0584e9")+
            (wakeBluetooth.Checked?(" " + I18n.Get("Bluetooth wake-up signal is sent during search.", "2966e19a2a95")):"")+
            (sendApple.Checked?(" " + I18n.Get("Apple’s own validation is sent to found AirDrop devices.", "2932f6d2fe5a")):""),
            "AirDrop Device Search",MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
        sendInfo.Text=I18n.Get("Search for visible AirDrop devices …", "04b60843517a");
        var peers=await engine.DiscoverAirDrop(new(adapter.Address,adapter.Id,AllowLan:sendLan.Checked,Confirm:true,Wake:wakeBluetooth.Checked,
            UseAppleIdentity:sendApple.Checked),lifetime.Token);
        if(IsDisposed || LocalSessionGuard.Covered || LocalUsers.Locked)return;
        if(peers.Length==0)
        {
            var wake=engine.BluetoothWakeStatus();
            sendInfo.Text=I18n.Get("No accessible AirDrop object found. Check address or AWDL interface.", "234b018e5eea")+
                (wakeBluetooth.Checked && wake is {Protocol:"airdrop",State:"unavailable"}?(" " + I18n.Get("Bluetooth signal not available.", "b34e762c261c")):"");
            return;
        }
        using var dialog=new Form();ServicesWindow.Style(dialog,I18n.Get("AirDrop devices", "46c662ca28b8"),new Size(850,390));
        var list=List(I18n.Get("Tested AirDrop items", "64255713958f"));
        list.Columns.Add("Name",230);list.Columns.Add(I18n.Get("Model", "ff461e69984d"),140);list.Columns.Add(I18n.Get("Address", "79e5cf20de0b"),275);list.Columns.Add("Port",80);
        foreach(var peer in peers)list.Items.Add(new ListViewItem([peer.Contact??peer.Name??peer.Instance,peer.Model??"",peer.Address,peer.Port.ToString()]){Tag=peer});
        list.MultiSelect=false;
        var use=MainWindow.Button(I18n.Get("Select", "0bf1eddb22bf"),true);use.Dock=DockStyle.Bottom;use.Enabled=false;use.DialogResult=DialogResult.OK;
        list.SelectedIndexChanged+=(_,_)=>use.Enabled=list.SelectedItems.Count==1;
        dialog.Controls.AddRange([list,use]);dialog.AcceptButton=use;
        if(dialog.ShowDialog(this)==DialogResult.OK && list.SelectedItems.Count==1 && list.SelectedItems[0].Tag is AirDropPeer chosen)
            UsePeer(chosen);
    }
    private async Task Inspect()
    {
        var adapter=Selected(sendAdapter);
        if(MessageBox.Show(this,"Just check the entered AirDrop item over TLS?",
            "Check the adjoining station",MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
        var peer=await engine.InspectAirDropPeer(new(adapter.Address,receiver.Text.Trim(),(int)port.Value,adapter.Id,sendLan.Checked,true,
            UseAppleIdentity:sendApple.Checked),lifetime.Token);
        if(!IsDisposed && !LocalSessionGuard.Covered && !LocalUsers.Locked)UsePeer(peer);
    }
    private void UsePeer(AirDropPeer peer)
    {
        receiver.Text=peer.Address;port.Value=peer.Port;
        reviewedPeer=peer;fingerprint.Text=peer.Fingerprint??"";
        sendInfo.Text=(peer.Name??I18n.Get("AirDrop device", "2741987a0163"))+" · "+peer.Model+(" " + I18n.Get("· Fingerprint checked for this session.", "31b2e2b4a720"));
    }
    private void RenderFiles()
    {
        files.Items.Clear();
        foreach(var item in selected)files.Items.Add(new ListViewItem([item.Name,TheaterMediaOptionsWindow.Bytes(item.Bytes),
            item.Link!=null?"Link":item.Folder?I18n.Get("Folder", "33029ba1208b"):item.Id!=null?"Download":I18n.Get("File", "e9028a569297")]){Tag=item});
        sendInfo.Text=selected.Count+(" " + I18n.Get("Entries selected.", "a7811b8c5e82"));
    }
    private void ChooseFiles()
    {
        using var picker=new OpenFileDialog{CheckFileExists=true,Multiselect=true,RestoreDirectory=true};
        if(picker.ShowDialog(this)!=DialogResult.OK)return;
        if(selected.Any(item=>item.Link!=null))throw new FormatException(I18n.Get("Provide files or links individually.", "22104b460851"));
        foreach(string path in picker.FileNames)
        {
            if(selected.Count>=AirDropProtocol.MaxOffers)break;
            using var file=LocalShareFiles.Open(path);
            if(!selected.Any(item=>string.Equals(item.Path,file.Name,StringComparison.OrdinalIgnoreCase)))
                selected.Add(new(null,file.Name,Path.GetFileName(file.Name),file.Length));
        }
        RenderFiles();
    }
    private void ChooseFolder()
    {
        if(selected.Any(item=>item.Link!=null))throw new FormatException(I18n.Get("Provide files or links individually.", "22104b460851"));
        using var picker=new FolderBrowserDialog{Description=I18n.Get("Select local folders including subfolders", "c30802a7e985")};
        if(picker.ShowDialog(this)!=DialogResult.OK || selected.Count>=AirDropProtocol.MaxOffers)return;
        string path=Path.TrimEndingDirectorySeparator(LocalShareFiles.ValidatePath(picker.SelectedPath));
        if(selected.Any(item=>string.Equals(item.Path,path,StringComparison.OrdinalIgnoreCase)))return;
        var members=LocalSendProtocol.FolderMembers(path).Take(AirDropProtocol.MaxFiles*2+1).ToArray();
        if(members.Count(item=>!item.Directory)>AirDropProtocol.MaxFiles || members.Count(item=>item.Directory)>AirDropProtocol.MaxFiles)
            throw new FormatException(I18n.Get("The selected folder is too large for a single AirDrop transfer.", "8f99bcfcd87c"));
        selected.Add(new(null,path,Path.GetFileName(path),members.Where(item=>!item.Directory).Sum(item=>new FileInfo(item.Path).Length),true));
        RenderFiles();
    }
    private void AddJobs(IEnumerable<string> ids)
    {
        if(selected.Any(item=>item.Link!=null))throw new FormatException(I18n.Get("Provide files or links individually.", "22104b460851"));
        foreach(string id in ids)
        {
            if(selected.Count>=AirDropProtocol.MaxOffers)break;
            var job=engine.Snapshot().Jobs.FirstOrDefault(item=>item.Id==id && item.Status=="Finished");
            if(job==null || selected.Any(item=>item.Id==id) || !File.Exists(job.File))continue;
            using var file=LocalShareFiles.Open(job.File);
            selected.Add(new(id,null,Path.GetFileName(file.Name),file.Length));
        }
    }
    private void ChooseJobs()
    {
        using var dialog=new Form();ServicesWindow.Style(dialog,I18n.Get("Ready downloads for AirDrop", "96e1ac448936"),new Size(800,435));
        var list=List(I18n.Get("Ready downloads", "acd8b0003f39"));Columns(list);
        foreach(var item in engine.Snapshot().Jobs.Where(job=>job.Status=="Finished" && File.Exists(job.File)))
            list.Items.Add(new ListViewItem([Path.GetFileName(item.File),TheaterMediaOptionsWindow.Bytes(new FileInfo(item.File).Length),"Download"]){Tag=item.Id});
        var add=MainWindow.Button(I18n.Get("Apply", "936378b371b9"),true);add.Dock=DockStyle.Bottom;add.DialogResult=DialogResult.OK;
        dialog.Controls.AddRange([list,add]);dialog.AcceptButton=add;
        if(dialog.ShowDialog(this)==DialogResult.OK){AddJobs(list.SelectedItems.Cast<ListViewItem>().Select(row=>(string)row.Tag!));RenderFiles();}
    }
    private void ChooseLinks()
    {
        if(selected.Any(item=>item.Link==null))throw new FormatException(I18n.Get("Provide files or links individually.", "22104b460851"));
        string? text=DeviceSharingWindow.AskText(this,I18n.Get("AirDrop · HTTP and HTTPS links", "deeecb9ca5d0"));
        if(text==null)return;
        foreach(string link in text.Split(['\r','\n'],StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries).Select(AirDropProtocol.Link))
        {
            if(selected.Count>=AirDropProtocol.MaxLinks)break;
            if(!selected.Any(item=>item.Link==link))selected.Add(new(null,null,link,0,Link:link));
        }
        RenderFiles();
    }
    private void Send()
    {
        var adapter=Selected(sendAdapter);
        if(reviewedPeer?.Fingerprint==null || reviewedPeer.Address!=receiver.Text.Trim() || reviewedPeer.Port!=(int)port.Value)
            throw new FormatException(I18n.Get("Select recipient and first check their AirDrop certificate.", "dff4520aa0fb"));
        var request=new AirDropSendRequest(adapter.Address,reviewedPeer.Address,(int)port.Value,reviewedPeer.Fingerprint,adapter.Id,
            name.Text,selected.Select(item=>item.Id).OfType<string>().ToArray(),
            selected.Where(item=>!item.Folder).Select(item=>item.Path).OfType<string>().ToArray(),
            selected.Where(item=>item.Folder).Select(item=>item.Path).OfType<string>().ToArray(),
            selected.Select(item=>item.Link).OfType<string>().ToArray(),reviewedPeer.Flags,
            format.SelectedIndex switch{1=>"dvzip",2=>"gzip",_=>"auto"},
            framing.SelectedIndex switch{1=>"length",2=>"chunked",_=>"auto"},sendLan.Checked,UseAppleIdentity:sendApple.Checked);
        var review=engine.PreviewAirDrop(request);
        using var dialog=new Form();ServicesWindow.Style(dialog,I18n.Get("Check AirDrop Release", "e9d9e1f93937"),new Size(910,560));
        var list=List(I18n.Get("Exact AirDrop release", "d3442229d26d"));Columns(list);
        foreach(var file in review.Files)list.Items.Add(new ListViewItem([file.Name,TheaterMediaOptionsWindow.Bytes(file.Bytes),I18n.Get("File", "e9028a569297")]));
        foreach(string dir in review.Folders)list.Items.Add(new ListViewItem([dir,"",I18n.Get("Folder", "33029ba1208b")]));
        foreach(string link in review.Links)list.Items.Add(new ListViewItem([link,"","Link"]));
        var info=new TextBox{Dock=DockStyle.Top,ReadOnly=true,Multiline=true,Height=96,AccessibleName=I18n.Get("Recipients and release to service data", "1c6efe4304fe"),
            Text=(reviewedPeer.Name??I18n.Get("AirDrop device", "2741987a0163"))+" · "+review.Receiver+":"+review.Port+"\r\n"+
                "TLS SHA-256 "+review.Fingerprint+"\r\n"+TheaterMediaOptionsWindow.Bytes(review.Bytes)+" · "+review.Format+" / "+review.Framing};
        var apply=MainWindow.Button(I18n.Get("Offering", "1012b9e6b48d"),true);apply.Dock=DockStyle.Bottom;apply.DialogResult=DialogResult.OK;
        var cancel=MainWindow.Button(I18n.Get("Cancel", "f7ff1178af20"));cancel.Dock=DockStyle.Bottom;cancel.DialogResult=DialogResult.Cancel;
        dialog.Controls.AddRange([list,info,cancel,apply]);dialog.AcceptButton=apply;dialog.CancelButton=cancel;
        if(dialog.ShowDialog(this)!=DialogResult.OK)return;
        engine.StartAirDrop(request with{Revision=review.Revision,Confirm=true});
    }
    private async Task StartReceive()
    {
        var adapter=Selected(receiveAdapter);
        var request=new AirDropReceiveRequest(adapter.Address,folder.Text,receiveName.Text,
            string.IsNullOrWhiteSpace(sender.Text)?null:sender.Text.Trim(),adapter.Id,(int)receivePort.Value,(int)minutes.Value,(long)limit.Value*1024*1024,
            advertise.Checked,receiveLan.Checked,string.IsNullOrWhiteSpace(senderFingerprint.Text)?null:senderFingerprint.Text,
            ContactsOnly:contactsOnly.Checked,UseAppleIdentity:receiveApple.Checked);
        var review=engine.PreviewAirDropReceive(request);
        string from=review.Sender??(review.ContactsOnly?I18n.Get("Verified contacts", "768bfe004811"):I18n.Get("visible counterparts on this local adapter", "5e03748b7865"));
        if(MessageBox.Show(this,$"{I18n.Get("AirDrop reception from", "dba863de8a95")} {from} {I18n.Get("For", "cd23c4c603b3")} {review.Minutes} minutes?\r\n\r\nAdapter: {review.Adapter}\r\n"+
            (I18n.Get("Destination:", "7dc0e2250a29") + " ")+folder.Text+("\r\n" + I18n.Get("Storage limit:", "eb422f78ad02") + " ")+TheaterMediaOptionsWindow.Bytes(review.MaximumBytes)+
            ("\r\n" + I18n.Get("Each tender must be accepted individually.", "cc3af40c066c")),"AirDrop reception",MessageBoxButtons.YesNo,
            MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
        var opened=await engine.StartAirDropReceive(request with{Revision=review.Revision,Confirm=true},lifetime.Token);
        if(IsDisposed || lifetime.IsCancellationRequested)
        {
            if(opened.Id!=null)await engine.StopAirDropReceive(new(opened.Id,true),CancellationToken.None);
            return;
        }
        ownedReceiveId=opened.Id;
    }
    private async Task StopReceive()
    {
        var status=engine.AirDropReceiveCurrent();
        if(status.Id!=null && await engine.StopAirDropReceive(new(status.Id,true),lifetime.Token))ownedReceiveId=null;
    }
    private void Decide(bool approve)
    {
        var status=engine.AirDropReceiveCurrent();
        if(status.Id==null || status.Offer==null || status.Offer.Revision!=displayedOffer)return;
        if(MessageBox.Show(this,approve?I18n.Get("Do you accept the AirDrop offer shown in full?", "c7b8965c1bc4"):I18n.Get("Reject the AirDrop offer?", "2d05a9a2db55"),
            "AirDrop",MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
        engine.ApproveAirDropReceive(new(status.Id,status.Offer.Id,status.Offer.Revision,approve,true));
    }
    private void RefreshStatus()
    {
        if(IsDisposed)return;
        if(LocalSessionGuard.Covered || LocalUsers.Locked)
        {
            fingerprint.Clear();reviewedPeer=null;session.Clear();offered.Items.Clear();receivedLinks.Clear();linksPanel.Visible=false;displayedOffer=null;
            return;
        }
        try
        {
            var sending=engine.AirDropCurrent();
            bool active=sending.State is "checking" or "connecting" or "awaiting-receiver" or "sending" or "awaiting-receipt";
            foreach(var control in sendOptions)control.Enabled=!busy && !active;
            send.Enabled=!busy && !active;stopSend.Enabled=active;
            if(sending.Id!=null)
            {
                sendInfo.Text=Stage(sending.State)+" · "+sending.Completed+"/"+sending.Total+" · "+
                    TheaterMediaOptionsWindow.Bytes(sending.Bytes)+" / "+TheaterMediaOptionsWindow.Bytes(sending.TotalBytes)+
                    (sending.File==null?"":" · "+sending.File)+(sending.Issue==null?"":" · "+sending.Issue);
                sendProgress.Value=sending.TotalBytes==0?(sending.State=="sent"?1000:0):(int)Math.Clamp(sending.Bytes*1000d/sending.TotalBytes,0,1000);
            }
            var incoming=engine.AirDropReceiveCurrent();
            bool listening=incoming.State is not ("idle" or "closed");
            foreach(var control in receiveOptions)control.Enabled=!busy && !listening;
            startReceive.Enabled=!busy && !listening;stopReceive.Enabled=listening;
            if(listening)
                session.Text=incoming.Adapter+":"+incoming.Port+(" " + I18n.Get("· up to", "53ce79cba12a") + " ")+incoming.Until?.LocalDateTime.ToString("t")+
                    ("\r\n" + I18n.Get("Own TLS SHA-256", "af350b88b98b") + " ")+incoming.Fingerprint+
                    (incoming.Offer==null?"":("\r\n" + I18n.Get("Channel", "c299f9b85cb2") + " ")+(incoming.Offer.Contact??incoming.Offer.Sender)+" · "+incoming.Offer.Address+
                        " · "+(incoming.Offer.Fingerprint??I18n.Get("without verified contact identity", "84af779cb6c4")));
            else{session.Clear();ownedReceiveId=null;}
            if(displayedOffer!=incoming.Offer?.Revision)
            {
                displayedOffer=incoming.Offer?.Revision;offered.Items.Clear();
                if(incoming.Offer!=null)
                {
                    foreach(var item in incoming.Offer.Files)offered.Items.Add(new ListViewItem([item.Path,
                        item.Bytes is {} size?TheaterMediaOptionsWindow.Bytes(size):"Unknown",item.Directory?I18n.Get("Folder", "33029ba1208b"):item.Type]));
                    foreach(string link in incoming.Offer.Links)offered.Items.Add(new ListViewItem([link,"","Link"]));
                }
            }
            accept.Enabled=reject.Enabled=incoming.Offer!=null && !busy;
            receiveInfo.Text=Stage(incoming.State)+(incoming.Discovery=="announced"?(" " + I18n.Get("· Visible", "1c72bfed976a")):incoming.Discovery=="restricted"?(" " + I18n.Get("· individual transmitters", "0eeb4e8a5e0a")):
                incoming.Discovery=="unavailable"?(" " + I18n.Get("· Service announcement not available", "636b2b4f3ea7")):"")+
                (incoming.Offer!=null?" · "+incoming.Offer.Sender+(" " + I18n.Get("· Still", "df5578793b63") + " ")+Math.Max(0,(int)((incoming.DecisionUntil??DateTimeOffset.UtcNow)-DateTimeOffset.UtcNow).TotalSeconds)+" s":
                 " · "+TheaterMediaOptionsWindow.Bytes(incoming.Bytes)+" empfangen")+(incoming.Issue==null?"":" · "+incoming.Issue);
            receiveProgress.Style=incoming.State=="receiving" && incoming.TotalBytes==null?ProgressBarStyle.Marquee:ProgressBarStyle.Continuous;
            receiveProgress.Value=incoming.TotalBytes is long total && total>0?(int)Math.Clamp(incoming.Bytes*1000d/total,0,1000):0;
            string urls=string.Join(Environment.NewLine,incoming.LastLinks??[]);
            if(receivedLinks.Text!=urls)receivedLinks.Text=urls;
            linksPanel.Visible=urls.Length>0;
        }
        catch(Exception error)when(error is not OutOfMemoryException){}
    }
    private void History()
    {
        using var dialog=new Form();ServicesWindow.Style(dialog,I18n.Get("AirDrop · History", "8d6385ce8343"),new Size(890,470));
        var list=List(I18n.Get("AirDrop transmission documents", "19f4441c8c2c"));
        list.Columns.Add(I18n.Get("Time", "74f24931f4dc"),145);list.Columns.Add(I18n.Get("Direction", "73ea47c950ba"),100);list.Columns.Add(I18n.Get("Peer", "6d1e0765218a"),220);list.Columns.Add("Status",155);list.Columns.Add(I18n.Get("Content", "0f55ff82f395"),180);
        foreach(var item in engine.AirDropHistory())list.Items.Add(new ListViewItem([item.Finished.LocalDateTime.ToString("g"),item.Direction=="send"?I18n.Get("Sent", "4b6a7afab7b4"):I18n.Get("Receive", "20f20868a0fe"),
            item.Peer,Stage(item.State),item.Files.Length+(" " + I18n.Get("Files ·", "ecc4b8a1c48d") + " ")+item.Directories+(" " + I18n.Get("Folders ·", "7fdba01e37ad") + " ")+item.Links+" Links"]));
        dialog.Controls.Add(list);dialog.ShowDialog(this);
    }
    private void Identity()
    {
        using var window=new AirDropIdentityWindow(engine);window.ShowDialog(this);ClearPeer();
    }
    private void Radio()
    {
        using var dialog=new AwdlSetupWindow(engine);
        if(dialog.ShowDialog(this)!=DialogResult.OK||dialog.SelectedAdapter is not {} adapter)return;
        RefreshAdapters();
        foreach(var combo in new[]{sendAdapter,receiveAdapter})
            foreach(var choice in combo.Items.Cast<AdapterChoice>())
                if(choice.Adapter.Id==adapter.Id&&choice.Adapter.Address==adapter.Address){combo.SelectedItem=choice;break;}
        ClearPeer();
    }
    private static string Stage(string state)=>state switch
    {
        "checking"=>I18n.Get("Checking files", "e46402077c6f"),"connecting"=>I18n.Get("Building up connection", "299df2114b1b"),"awaiting-receiver"=>I18n.Get("Wait for recipients", "4351efeea83a"),
        "sending"=>I18n.Get("Send", "079bef4e232f"),"awaiting-receipt"=>I18n.Get("Waiting for acknowledgement of receipt", "b3a800483d26"),"sent"=>I18n.Get("Sent", "4b6a7afab7b4"),"received"=>I18n.Get("Receive", "20f20868a0fe"),
        "listening"=>I18n.Get("Reception ready", "cb427f525ebd"),"awaiting-approval"=>I18n.Get("Offer awaits acceptance", "67ed51b387d2"),"receiving"=>I18n.Get("Receive", "20f20868a0fe"),
        "closed" or "idle"=>I18n.Get("Off-set", "a21a51888215"),"rejected"=>I18n.Get("Rejected", "a9148e8654e8"),"cancelled"=>"Canceled","timed-out"=>I18n.Get("Time limit reached", "407e1a8d1790"),
        "partial"=>I18n.Get("Partially finished", "fd3650dbd24a"),_=>I18n.Get("Error", "f6cc01cb7edb")
    };
}
