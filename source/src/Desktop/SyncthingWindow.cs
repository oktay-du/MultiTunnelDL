using MultiTunnelDL.Core;

internal sealed class SyncthingWindow:Form
{
    private sealed record AdapterChoice(LocalLinkAdapter Adapter)
    {public override string ToString()=>Adapter.Name+" · "+Adapter.Address;}
    private sealed record Selection(string Value,int Kind,string Name){public override string ToString()=>Name;}
    private sealed record SessionChoice(string? Id,string Label){public override string ToString()=>Label;}
    private readonly Engine engine;
    private readonly PrivateMediaDiscovered? discovered;
    private readonly List<string> items=[],paths=[],folders=[];
    private readonly ComboBox adapters=new(){DropDownStyle=ComboBoxStyle.DropDownList,Width=330,AccessibleName="Syncthing-Netzwerkadapter"};
    private readonly ComboBox sessions=new(){DropDownStyle=ComboBoxStyle.DropDownList,Width=365,AccessibleName=I18n.Get("Select Syncthing Connection", "db65d048abf3")};
    private readonly TextBox own=new(){Dock=DockStyle.Fill,ReadOnly=true,AccessibleName=I18n.Get("Own syncthing device ID", "05a027df46c7")};
    private readonly TextBox remoteId=new(){Dock=DockStyle.Fill,AccessibleName=I18n.Get("Removed syncthing device ID", "d19c3e45f3d5")};
    private readonly TextBox peer=new(){Width=170,PlaceholderText=I18n.Get("Device IP", "2f7a6e8e721c"),AccessibleName=I18n.Get("Syncthing counterpart", "f81a73b06fa9")};
    private readonly TextBox folder=new(){Width=180,PlaceholderText=I18n.Get("Common folder ID", "c92aafaf2ebd"),AccessibleName=I18n.Get("Syncthing folder ID", "f05634bdd272")};
    private readonly TextBox name=new(){Width=145,Text="MultiTunnelDL",AccessibleName=I18n.Get("Device name", "a3865c570e51")};
    private readonly NumericUpDown port=new(){Minimum=0,Maximum=65535,Value=22000,Width=80,AccessibleName="Syncthing-TCP-Port"};
    private readonly NumericUpDown minutes=new(){Minimum=1,Maximum=120,Value=30,Width=65,AccessibleName=I18n.Get("Connection time in minutes", "f3407b7e54e4")};
    private readonly NumericUpDown maximum=new(){Minimum=1,Maximum=1048576,Value=1024,Width=95,AccessibleName=I18n.Get("Reception limit in MiB", "ec8889fd5deb")};
    private readonly CheckBox listen=new(){Text=I18n.Get("Waiting for connection", "63f7e519a869"),AutoSize=true};
    private readonly CheckBox receive=new(){Text=I18n.Get("Retrieve files of the device", "fb497f65356a"),AutoSize=true};
    private readonly CheckBox continuous=new(){Text=I18n.Get("Continuous alignment of folders", "28d4ae2b620d"),AutoSize=true};
    private readonly ComboBox folderMode=new(){DropDownStyle=ComboBoxStyle.DropDownList,Width=165,AccessibleName="Syncthing-Ordnerart"};
    private static readonly string[] FolderModes=["send-receive","send-only","receive-only"];
    private readonly CheckBox deletes=new(){Text=I18n.Get("Transferred cancellations", "03db6a6f91ab"),AutoSize=true,
        AccessibleDescription=I18n.Get("Allows both devices to take deletions in the selected folder.", "b130d116b562")};
    private readonly CheckBox reconnect=new(){Text=I18n.Get("Restoring connection", "985fc83e5e18"),AutoSize=true};
    private readonly CheckBox announce=new(){Text=I18n.Get("Visible on the local network", "1dafd3bf5ea0"),AutoSize=true};
    private readonly CheckBox resumePartial=new(){Text=I18n.Get("Continue incomplete files", "fa5ecac0eaf0"),AutoSize=true,Checked=true};
    private readonly CheckBox sharePartial=new(){Text=I18n.Get("Offer test subblocks", "845c901e8f7f"),AutoSize=true,AccessibleDescription=I18n.Get("In the bidirectional folder, other confirmed devices are allowed to retrieve already tested blocks during transmission.", "c6298215b186")};
    private readonly TextBox directory=new(){Dock=DockStyle.Fill,ReadOnly=true,AccessibleName=I18n.Get("Syncthing reception folder", "f42b2caf2257")};
    private readonly ListBox sending=new(){Dock=DockStyle.Fill,SelectionMode=SelectionMode.MultiExtended,AccessibleName="Syncthing-Freigabedateien"};
    private readonly ListView receiving=new(){Dock=DockStyle.Fill,View=View.Details,FullRowSelect=true,CheckBoxes=true,AccessibleName=I18n.Get("Syncthing file index of the counterpart", "b20ba483fcb6")};
    private readonly Label status=new(){Dock=DockStyle.Fill,UseMnemonic=false,AccessibleName=I18n.Get("Syncthing connection status", "1972f0c186f0")};
    private readonly ProgressBar progress=new(){Dock=DockStyle.Fill,Maximum=1000,AccessibleName=I18n.Get("Syncthing reception progress", "fc6aabb0b738")};
    private readonly Button create=MainWindow.Button(I18n.Get("Create device ID …", "dcbd2abb6156")),start=MainWindow.Button(I18n.Get("Connect …", "9d91c6cb3193"),true),
        stop=MainWindow.Button(I18n.Get("Disconnect", "6a5ca09ccfe0")),download=MainWindow.Button(I18n.Get("Download the selection …", "49c1bc246613"),true);
    private readonly Button saved=MainWindow.Button(I18n.Get("Stored folders …", "0eb5363e3a8b"));
    private readonly Button partialFiles=MainWindow.Button(I18n.Get("Partial files …", "6f9ffe54a8ad"));
    private readonly Button versionOptions=MainWindow.Button(I18n.Get("Versioning: From …", "5680a7acff6e"));
    private readonly Button versionsButton=MainWindow.Button("Dateiversionen …");
    private readonly Button differences=MainWindow.Button(I18n.Get("Folder deviations …", "f040d65707f4"));
    private readonly Button routeOptions=MainWindow.Button("Ersatzwege …");
    private SyncthingRoute[] alternativeRoutes=[];
    private SyncthingVersionOptions versioning=new();
    private readonly CancellationTokenSource lifetime=new();
    private readonly System.Windows.Forms.Timer timer=new(){Interval=400};
    private string[] previousIndex=[];
    private string? selectedSession;
    private bool busy,transferring,changingSessions;
    internal SyncthingWindow(Engine engine,IEnumerable<string>? selected=null,WindowsDirectEndpoint? endpoint=null,PrivateMediaDiscovered? discovered=null)
    {
        this.engine=engine;this.discovered=discovered;items.AddRange((selected??[]).Take(32));ServicesWindow.Style(this,"Syncthing-Dateiaustausch",new Size(1100,730));
        MinimumSize=new Size(710,515);FormBorderStyle=FormBorderStyle.Sizable;
        var layout=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=1,RowCount=4,Padding=new Padding(10)};
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));layout.RowStyles.Add(new RowStyle(SizeType.Percent,100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));Controls.Add(layout);
        var setup=Grid(7);Row(setup,0,I18n.Get("Own device ID", "3dadd110b8c5"),WithButtons(own,create,Button(I18n.Get("Copy", "472050b730a6"),()=>{if(own.Text.Length>0)Clipboard.SetText(own.Text);})));
        folderMode.Items.AddRange([I18n.Get("Send and receive", "62adb647a9a0"),I18n.Get("Only send", "f125c61da192"),I18n.Get("Only received", "33c5946cd962")]);folderMode.SelectedIndex=0;
        Row(setup,1,"Adapter",Bar(adapters,Button(I18n.Get("Refresh", "96bf0098166f"),Adapters)));
        Row(setup,2,I18n.Get("Peer", "6d1e0765218a"),Bar(peer,port,listen,name,routeOptions));Row(setup,3,I18n.Get("Removed device ID", "85944d149243"),remoteId);
        Row(setup,4,I18n.Get("Folder ID", "8f6510c42fd5"),Bar(folder,minutes,new Label{Text=I18n.Get("Minutes", "135cc4d303fb"),AutoSize=true},maximum,new Label{Text="MiB",AutoSize=true},receive));
        Row(setup,5,I18n.Get("Local folder", "232bf113dc1b"),WithButtons(directory,Button(I18n.Get("Folder …", "779b440cbf2e"),ChooseDirectory)));
        Row(setup,6,I18n.Get("Reconciliation", "440004f1b0a3"),Bar(continuous,folderMode,deletes,reconnect,announce,resumePartial,sharePartial,saved,partialFiles,versionOptions,versionsButton));layout.Controls.Add(setup,0,0);
        var middle=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=2,RowCount=1};
        middle.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,40));middle.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,60));layout.Controls.Add(middle,0,1);
        var sendGroup=new GroupBox{Text=I18n.Get("Own shared files", "642dc5dfb3d5"),Dock=DockStyle.Fill};var receiveGroup=new GroupBox{Text=I18n.Get("Files of the counterpart", "ef0baab9e7f5"),Dock=DockStyle.Fill};
        var sendActions=Bar(Button(I18n.Get("Files …", "694a22f7c5b8"),ChooseFiles),Button(I18n.Get("Folder …", "779b440cbf2e"),ChooseFolder),Button(I18n.Get("Remove", "3828375a2d45"),Remove));sendActions.Dock=DockStyle.Bottom;
        sendGroup.Controls.Add(sending);sendGroup.Controls.Add(sendActions);middle.Controls.Add(sendGroup,0,0);
        receiving.Columns.Add(I18n.Get("File", "e9028a569297"),300);receiving.Columns.Add("Bytes",110);receiving.Columns.Add(I18n.Get("Blocks", "c49522c2de81"),70);receiving.Columns.Add(I18n.Get("Amended", "d63c93a908a9"),120);
        receiveGroup.Controls.Add(receiving);download.Dock=DockStyle.Bottom;receiveGroup.Controls.Add(download);middle.Controls.Add(receiveGroup,1,0);
        layout.Controls.Add(Bar(sessions,start,stop,differences,Button(I18n.Get("History …", "5fb2f7b7bbf3"),History)),0,2);
        var bottom=Grid(2);Row(bottom,0,I18n.Get("Progress", "abfc3f29bb60"),progress);Row(bottom,1,"Status",status);status.Height=44;layout.Controls.Add(bottom,0,3);
        directory.Text=Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        continuous.CheckedChanged+=(_,_)=>{
            if(continuous.Checked){directory.Clear();receive.Checked=true;reconnect.Checked=true;}
            else{deletes.Checked=false;if(directory.Text.Length==0)directory.Text=Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);}
            RefreshView();
        };
        listen.CheckedChanged+=(_,_)=>{if(!listen.Checked)announce.Checked=false;RefreshView();};
        saved.Click+=(_,_)=>Safe(SavedFolders);
        routeOptions.Click+=(_,_)=>Safe(EditRoutes);
        reconnect.CheckedChanged+=(_,_)=>RefreshView();
        partialFiles.Click+=async(_,_)=>await Run(ClearPartial);
        versionOptions.Click+=(_,_)=>Safe(EditVersionOptions);
        versionsButton.Click+=(_,_)=>Safe(ShowVersions);
        differences.Click+=(_,_)=>Safe(ShowFolderDifferences);
        folderMode.SelectedIndexChanged+=(_,_)=>deletes.Text=folderMode.SelectedIndex==2?I18n.Get("Remove deletions", "89f2118d260b"):I18n.Get("Transferred cancellations", "03db6a6f91ab");
        create.Click+=(_,_)=>Safe(CreateIdentity);
        start.Click+=async(_,_)=>await Run(Start);
        stop.Click+=async(_,_)=>await Run(async()=>
        {
            if(selectedSession!=null&&Confirm(I18n.Get("Quitting a Selected Syncthing Connection?", "d63f7b6332ac")))
            {
                await engine.StopSyncthing(new(selectedSession,true),lifetime.Token);
                selectedSession=null;RefreshSessions();
            }
        });
        sessions.SelectedIndexChanged+=(_,_)=> 
        {
            if(changingSessions)return;
            selectedSession=(sessions.SelectedItem as SessionChoice)?.Id;
            previousIndex=[];receiving.Items.Clear();RefreshView();
        };
        download.Click+=async(_,_)=>await Receive();
        Adapters();RenderFiles();own.Text=engine.OwnSyncthingDevice()?.DeviceId??"";
        if(endpoint!=null)
        {
            for(int i=0;i<adapters.Items.Count;i++)if(adapters.Items[i] is AdapterChoice choice&&choice.Adapter.Id==endpoint.AdapterId&&choice.Adapter.Address==endpoint.Adapter)
            {adapters.SelectedIndex=i;break;}
            peer.Text=endpoint.Peer;
        }
        if(discovered!=null){port.Value=discovered.Port;remoteId.Text=discovered.DeviceId??"";}
        if(discovered==null&&endpoint==null)selectedSession=engine.SyncthingSessions().LastOrDefault(item=>item.State!="closed")?.Id;
        timer.Tick+=(_,_)=>RefreshView();timer.Start();RefreshView();
        FormClosed+=(_,_)=>{timer.Stop();timer.Dispose();lifetime.Cancel();lifetime.Dispose();};
    }
    private static FlowLayoutPanel Bar(params Control[] controls)
    {var bar=new FlowLayoutPanel{Dock=DockStyle.Fill,AutoSize=true,WrapContents=true,Padding=new Padding(1)};bar.Controls.AddRange(controls);return bar;}
    private static TableLayoutPanel Grid(int rows)
    {
        var grid=new TableLayoutPanel{Dock=DockStyle.Fill,AutoSize=true,ColumnCount=2,RowCount=rows};
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,155));grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));return grid;
    }
    private static void Row(TableLayoutPanel grid,int row,string title,Control control)
    {grid.Controls.Add(new Label{Text=title,AutoSize=true,Anchor=AnchorStyles.Left},0,row);grid.Controls.Add(control,1,row);}
    private static TableLayoutPanel WithButtons(Control control,params Button[] buttons)
    {
        var grid=new TableLayoutPanel{Dock=DockStyle.Fill,AutoSize=true,ColumnCount=buttons.Length+1};
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));grid.Controls.Add(control,0,0);
        for(int i=0;i<buttons.Length;i++){grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));grid.Controls.Add(buttons[i],i+1,0);}
        return grid;
    }
    private Button Button(string caption,Action command)
    {var button=MainWindow.Button(caption);button.Click+=(_,_)=>Safe(command);return button;}
    private bool Confirm(string question)=>!LocalUsers.Locked&&!LocalSessionGuard.Covered&&
        MessageBox.Show(this,question,"Syncthing",MessageBoxButtons.YesNo,MessageBoxIcon.Question)==DialogResult.Yes;
    private void Safe(Action action)
    {
        if(LocalUsers.Locked||LocalSessionGuard.Covered)return;
        try{action();}catch(Exception error)when(error is not OutOfMemoryException){MessageBox.Show(this,I18n.Display(error.Message),"Syncthing");}
    }
    private async Task Run(Func<Task> action)
    {
        if(busy||LocalUsers.Locked||LocalSessionGuard.Covered)return;busy=true;RefreshView();
        try{await action();}catch(OperationCanceledException){}
        catch(Exception error)when(error is not OutOfMemoryException){if(!IsDisposed)MessageBox.Show(this,I18n.Display(error.Message),"Syncthing");}
        finally{busy=false;if(!IsDisposed)RefreshView();}
    }
    private void CreateIdentity()
    {
        if(Confirm(I18n.Get("Create a permanent syncthing device ID for this multitunnelDL profile?", "e439aff16a2e")))
            own.Text=engine.PrepareSyncthingIdentity(new(true)).DeviceId;
    }
    private void Adapters()
    {
        var old=(adapters.SelectedItem as AdapterChoice)?.Adapter;adapters.Items.Clear();
        foreach(var item in Engine.DeviceLinkAdapters())adapters.Items.Add(new AdapterChoice(item));
        if(adapters.Items.Count>0&&old==null)adapters.SelectedIndex=0;
        if(old!=null)for(int i=0;i<adapters.Items.Count;i++)if(adapters.Items[i] is AdapterChoice choice&&choice.Adapter.Id==old.Id&&choice.Adapter.Address==old.Address)
            {adapters.SelectedIndex=i;break;}
    }
    private void ChooseDirectory()
    {if(selectedSession!=null&&engine.SyncthingCurrent(selectedSession).State is not ("idle" or "closed"))return;
        using var dialog=new FolderBrowserDialog{SelectedPath=directory.Text};if(dialog.ShowDialog(this)==DialogResult.OK)directory.Text=dialog.SelectedPath;}
    private void RenderFiles()
    {
        sending.Items.Clear();var jobs=engine.Snapshot().Jobs;
        foreach(var id in items)sending.Items.Add(new Selection(id,0,Path.GetFileName(jobs.FirstOrDefault(job=>job.Id==id)?.File??id)));
        foreach(var path in paths)sending.Items.Add(new Selection(path,1,Path.GetFileName(path)));
        foreach(var folder in folders)sending.Items.Add(new Selection(folder,2,folder));
    }
    private void ChooseFiles()
    {
        if(continuous.Checked)return;
        using var dialog=new OpenFileDialog{Multiselect=true};if(dialog.ShowDialog(this)!=DialogResult.OK)return;
        foreach(var path in dialog.FileNames)if(items.Count+paths.Count+folders.Count<32&&!paths.Contains(path,StringComparer.OrdinalIgnoreCase))paths.Add(path);
        RenderFiles();
    }
    private void ChooseFolder()
    {
        if(continuous.Checked)return;
        using var dialog=new FolderBrowserDialog();if(dialog.ShowDialog(this)==DialogResult.OK&&items.Count+paths.Count+folders.Count<32&&!folders.Contains(dialog.SelectedPath))
            folders.Add(dialog.SelectedPath);
        RenderFiles();
    }
    private void Remove()
    {
        foreach(var item in sending.SelectedItems.Cast<Selection>().ToArray())
            if(item.Kind==0)items.Remove(item.Value);else if(item.Kind==1)paths.Remove(item.Value);else folders.Remove(item.Value);
        RenderFiles();
    }
    private async Task Start()
    {
        var adapter=(adapters.SelectedItem as AdapterChoice)?.Adapter??throw new FormatException(I18n.Get("Select a local adapter.", "acd80439d2b0"));
        if(continuous.Checked&&string.IsNullOrWhiteSpace(directory.Text))throw new FormatException(I18n.Get("Select the common synchronization folder.", "a9374d25a7e6"));
        var request=new SyncthingRequest(adapter.Address,peer.Text,remoteId.Text,folder.Text,name.Text,folder.Text,
            continuous.Checked?null:items.ToArray(),continuous.Checked?null:paths.ToArray(),continuous.Checked?null:folders.ToArray(),
            receive.Checked&&!continuous.Checked?directory.Text:null,(int)port.Value,listen.Checked,(int)minutes.Value,(long)maximum.Value*1048576,adapter.Id,
            SyncDirectory:continuous.Checked?directory.Text:null,PropagateDeletes:continuous.Checked&&deletes.Checked,
            Reconnect:reconnect.Checked,Announce:listen.Checked&&announce.Checked,ResumePartial:resumePartial.Checked,
            Versioning:continuous.Checked?versioning:null,Mode:continuous.Checked?FolderModes[Math.Max(0,folderMode.SelectedIndex)]:"send-receive",
            Alternatives:!listen.Checked&&reconnect.Checked?alternativeRoutes:null,SharePartial:continuous.Checked&&folderMode.SelectedIndex==0&&sharePartial.Checked);
        var review=engine.PreviewSyncthing(request);
        string question=review.SyncDirectory!=null?
            (I18n.Get("Folder", "33029ba1208b") + " ")+review.SyncDirectory+(" " + I18n.Get("For", "cd23c4c603b3") + " ")+review.Minutes+(" " + I18n.Get("minutes with", "1cdd827fddbc") + " ")+review.DeviceId+(" " + I18n.Get("Reconciliation (", "bce9159db498"))+
            (review.Mode=="send-only"?I18n.Get("Send only", "a96f5fa78f73"):review.Mode=="receive-only"?I18n.Get("only received", "98b56c9e9fe9"):I18n.Get("both directions", "7b22a10a70fd"))+")?\n"+
            (review.PropagateDeletes?I18n.Get("Deletions are also transmitted.", "eee9decf2155"):I18n.Get("In the case of competing amendments, both versions are obtained.", "de3ca4a3fa31")):
            (I18n.Get("Syncthing folder", "4e9773b7da20") + " ")+review.Folder+(" " + I18n.Get("With the apparatus", "e39f1dc5c6ab") + " ")+review.DeviceId+(" " + I18n.Get("connecting; and", "ea6b46d10eae") + " ")+review.Entries.Count(item=>!item.Directory)+(" " + I18n.Get("Do you offer verified files?", "d7e5ab1dc5e4"));
        if(discovered!=null)question+=("\n" + I18n.Get("Compare device ID with the display of the other Syncthing device.", "fa2ba2ac4a05"));
        if(review.IgnorePatterns>0)question+=("\n" + I18n.Get("Local .stignore exclusion rules are taken into account.", "1e3dae3b93b5"));
        if(review.Reconnect)question+=("\n" + I18n.Get("Interrupted connections are re-established within the release period.", "4a8524177d10"));
        if(review.Routes is {Length:>1} routes)
            question+=("\n\n" + I18n.Get("Released paths for the same device ID:", "2eba2b952a98") + "\n")+string.Join("\n",routes.Select(RouteLabel));
        if(review.SharePartial)question+=("\n" + I18n.Get("Tested, still incomplete file blocks are released as long as the selected folder and the respective device are confirmed.", "e70c56877b45"));
        if(review.ResumePartial&&(review.Receive||review.SyncDirectory!=null))question+=("\n" + I18n.Get("Tested subblocks can be reused at the next confirmed reception.", "565ed5b5c74f"));
        if(review.Announce)question+=("\n" + I18n.Get("The device ID and the port are announced on the local network.", "83aeb2b36cdb"));
        if(review.SyncDirectory!=null)question+=("\n" + I18n.Get("Other confirmed devices of the same folder can be connected at the same time.", "2fe241e3c29b"));
        if(review.Versioning is {Mode:not "off"})
            question+=("\n" + I18n.Get("Archive old versions for changes that have been removed; the configured retention limit may remove older archived versions.", "539b15f4b866"));
        if(Confirm(question))
        {
            var result=await engine.StartSyncthing(request with{Confirm=true,Revision=review.Revision},lifetime.Token);
            selectedSession=result.Id;previousIndex=[];receiving.Items.Clear();RefreshSessions();
        }
    }
    private void SavedFolders()
    {
        using var dialog=new Form();ServicesWindow.Style(dialog,I18n.Get("Memory synchronization folders", "544671cfa6fc"),new Size(810,390));
        var table=new ListView{View=View.Details,Dock=DockStyle.Fill,FullRowSelect=true,MultiSelect=false,
            AccessibleName=I18n.Get("Stored Syncthing folders", "2a1e204b5ac8")};
        table.Columns.Add(I18n.Get("Folder", "33029ba1208b"),250);table.Columns.Add(I18n.Get("Folder ID", "8f6510c42fd5"),130);table.Columns.Add(I18n.Get("Device", "b32db78620d9"),190);table.Columns.Add(I18n.Get("Files", "09cce161bf4c"),75);table.Columns.Add(I18n.Get("Final reconciliation", "5f0bcb1cce57"),150);
        foreach(var view in engine.SyncthingFolderViews())table.Items.Add(new ListViewItem([view.Directory,view.Folder,
            view.DeviceId,view.Files.ToString("N0"),view.Updated.ToLocalTime().ToString("g")]){Tag=view});
        var choose=MainWindow.Button(I18n.Get("Select", "0bf1eddb22bf"),true);choose.Dock=DockStyle.Bottom;
        choose.Click+=(_,_)=>{if(table.SelectedItems.Count==1)dialog.DialogResult=DialogResult.OK;};
        table.DoubleClick+=(_,_)=>{if(table.SelectedItems.Count==1)dialog.DialogResult=DialogResult.OK;};
        dialog.Controls.Add(table);dialog.Controls.Add(choose);
        if(dialog.ShowDialog(this)!=DialogResult.OK||table.SelectedItems.Count!=1||table.SelectedItems[0].Tag is not SyncthingFolderView selected)return;
        continuous.Checked=true;directory.Text=selected.Directory;folder.Text=selected.Folder;remoteId.Text=selected.DeviceId;
        peer.Text=selected.Peer??"";port.Value=Math.Clamp(selected.Port,0,65535);listen.Checked=selected.Listen;deletes.Checked=selected.PropagateDeletes;
        reconnect.Checked=selected.Reconnect;announce.Checked=selected.Listen&&selected.Announce;resumePartial.Checked=selected.ResumePartial;sharePartial.Checked=selected.SharePartial;
        alternativeRoutes=selected.Alternatives??[];RouteCaption();
        versioning=SyncthingVersionArchive.Normalize(selected.Versioning);VersionCaption();
        folderMode.SelectedIndex=Math.Max(0,Array.IndexOf(FolderModes,selected.Mode));
        adapters.SelectedIndex=-1;
        for(int i=0;i<adapters.Items.Count;i++)if(adapters.Items[i] is AdapterChoice choice&&choice.Adapter.Id==selected.AdapterId&&choice.Adapter.Address==selected.Adapter)
        {adapters.SelectedIndex=i;break;}
    }
    private static string RouteLabel(SyncthingRoute route)=>route.Adapter+" → "+route.Peer+" · Port "+route.Port;
    private void RouteCaption()=>routeOptions.Text=alternativeRoutes.Length==0?"Ersatzwege …":$"Ersatzwege ({alternativeRoutes.Length}) …";
    private void EditRoutes()
    {
        var initial=alternativeRoutes.Select(route=>new NearbyRecoveryPath(route.Adapter,route.Peer,route.Port,route.AdapterId)).ToArray();
        var selected=NearbyRecoveryRoutesWindow.Edit(this,engine,initial,true,(int)port.Value,5);
        if(selected==null)return;
        alternativeRoutes=selected.Select(route=>new SyncthingRoute(route.Adapter,route.Peer,route.Port,route.AdapterId)).ToArray();
        if(alternativeRoutes.Length>0)reconnect.Checked=true;
        RouteCaption();
    }
    private void ShowFolderDifferences()
    {
        if(selectedSession==null)return;
        var view=engine.SyncthingCurrent(selectedSession);
        string action=view.FolderMode=="send-only"?"override":view.FolderMode=="receive-only"?"restore":
            throw new FormatException(I18n.Get("Select a folder connection with send-only or receive-only mode.", "ba1d0f97e631"));
        var request=new SyncthingFolderActionRequest(selectedSession,action);
        var review=engine.PreviewSyncthingFolderAction(request);
        using var dialog=new Form();
        ServicesWindow.Style(dialog,I18n.Get("Folder deviations", "a277c4fe87a1"),new Size(950,460));dialog.FormBorderStyle=FormBorderStyle.Sizable;
        var list=new ListView{Dock=DockStyle.Fill,View=View.Details,FullRowSelect=true,CheckBoxes=true,AccessibleName=I18n.Get("Select folder deviations", "e14860486cfd")};
        foreach(var (label,width) in new[]{(I18n.Get("File", "e9028a569297"),350),(I18n.Get("Local", "f69c25b51b80"),135),(I18n.Get("Peer", "6d1e0765218a"),135),(I18n.Get("Action", "a4ad259e71cb"),270)})list.Columns.Add(label,width);
        foreach(var item in review.Items)
            list.Items.Add(new ListViewItem([item.Name,item.LocalState,item.RemoteState,item.Outcome+(item.CanApply?"":(" " + I18n.Get("· Locked", "24df89e2f7d3")))]){Tag=item});
        var message=new Label{Dock=DockStyle.Bottom,Height=37,UseMnemonic=false,AccessibleName=I18n.Get("Status of folder deviations", "b0ed126deee1"),
            Text=review.Limited?I18n.Get("The first 128 deviations. Reload after the matching.", "ba2f91f25a2d"):review.Items.Length+(" " + I18n.Get("Derogation(s)", "75e2e49ae287"))};
        var actions=Bar();actions.Dock=DockStyle.Bottom;
        var apply=MainWindow.Button(action=="override"?I18n.Get("Distribute local versions …", "75aa2a5ab195"):I18n.Get("Restoring Cluster Version …", "d59b0f51c5f3"),true);
        var close=MainWindow.Button(I18n.Get("Close", "b808f6e97075"));
        actions.Controls.AddRange([apply,close]);dialog.Controls.AddRange([list,message,actions]);dialog.CancelButton=close;
        list.ItemCheck+=(_,e)=>{if(list.Items[e.Index].Tag is SyncthingFolderActionItem {CanApply:false})e.NewValue=CheckState.Unchecked;};
        using var operation=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        apply.Click+=async(_,_)=>{
            string[] names=list.CheckedItems.Cast<ListViewItem>().Select(row=>row.Tag).OfType<SyncthingFolderActionItem>().Where(item=>item.CanApply)
                .Select(item=>item.Name).ToArray();
            if(names.Length==0)return;
            try
            {
                var selectedRequest=request with{Names=names};
                var selectedReview=engine.PreviewSyncthingFolderAction(selectedRequest);
                int removals=selectedReview.Items.Count(item=>item.RemoteDelete);
                string question=action=="override"?$"{names.Length} Provide local versions for the common folder?"+
                    (removals>0?$"\n{removals} Removed versions are announced as deletion.":""):
                    $"{names.Length} Recover cluster versions? Changed local files remain as conflict copies.";
                if(MessageBox.Show(dialog,question,"Folder deviations",MessageBoxButtons.YesNo,MessageBoxIcon.Question,
                    MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
                apply.Enabled=false;
                var result=await engine.ApplySyncthingFolderAction(selectedRequest with{Revision=selectedReview.Revision,Confirm=true},operation.Token);
                if(!dialog.IsDisposed)
                {
                    message.Text=$"{result.Applied} {I18n.Get("applied ·", "481d00fcccfd")} {result.Failed} offen"+(result.Published?(" " + I18n.Get("· Index sent", "e0bc2fdc00b0")):"");
                    if(result.Issues.Length>0)message.Text+=" · "+result.Issues[0];
                    foreach(ListViewItem row in list.CheckedItems.Cast<ListViewItem>().ToArray())row.Checked=false;
                }
            }
            catch(OperationCanceledException){if(!dialog.IsDisposed)message.Text=I18n.Get("The process is terminated.", "77ce6237bdfe");}
            catch(Exception error)when(error is not OutOfMemoryException)
            {if(!dialog.IsDisposed)message.Text=error is FormatException?error.Message:I18n.Get("Check folder deviations again.", "510cf097aa8b");}
            finally{if(!dialog.IsDisposed)apply.Enabled=true;}
        };
        close.Click+=(_,_)=>dialog.Close();dialog.FormClosed+=(_,_)=>operation.Cancel();
        dialog.ShowDialog(this);
    }
    private void VersionCaption()=>versionOptions.Text=(I18n.Get("Versioning:", "9638599857ca") + " ")+(versioning.Mode switch
    {"trashcan"=>I18n.Get("Recycle bin", "76cad43f9531"),"simple"=>I18n.Get("Simple", "f43517d47644"),"staggered"=>I18n.Get("Staggered", "c584870fc32b"),_=>I18n.Get("Off", "f0ce94502ed9")})+" …";
    private void EditVersionOptions()
    {
        using var dialog=new Form();
        ServicesWindow.Style(dialog,I18n.Get("Syncthing file versioning", "dfb5403040de"),new Size(690,305));
        var grid=ServicesWindow.Grid(dialog,6);
        string[] modes=["off","trashcan","simple","staggered"];
        var mode=new ComboBox{DropDownStyle=ComboBoxStyle.DropDownList,Dock=DockStyle.Fill,AccessibleName=I18n.Get("Type of versioning", "eeddbf5f2eef")};
        mode.Items.AddRange([I18n.Get("Off", "f0ce94502ed9"),I18n.Get("Latest version (paper basket)", "658086a14d30"),I18n.Get("Latest N versions", "744bdedb5364"),I18n.Get("Staggered time intervals", "1529cb2b8916")]);
        mode.SelectedIndex=Math.Max(0,Array.IndexOf(modes,versioning.Mode));
        var keep=new NumericUpDown{Minimum=1,Maximum=2048,Value=versioning.Keep,Dock=DockStyle.Fill,AccessibleName=I18n.Get("Versions per file", "6f3e7014bbd2")};
        var days=new NumericUpDown{Minimum=0,Maximum=3650,Value=versioning.MaxDays,Dock=DockStyle.Fill,AccessibleName=I18n.Get("Storage in days", "7292a4b7da8c")};
        var bytes=new NumericUpDown{Minimum=1,Maximum=1048576,Value=Math.Clamp(versioning.MaximumBytes/1048576m,1,1048576),
            Dock=DockStyle.Fill,AccessibleName=I18n.Get("Maximum archive size in MiB", "3339e1628158")};
        ServicesWindow.Row(grid,I18n.Get("Storage", "dc638eb05ad9"),mode,0);ServicesWindow.Row(grid,I18n.Get("File versions", "f1f6181b3306"),keep,1);
        ServicesWindow.Row(grid,I18n.Get("Age (0 = unlimited)", "0fc839752031"),days,2);ServicesWindow.Row(grid,I18n.Get("Storage Limit (MiB)", "e1b394356e72"),bytes,3);
        var note=new Label{Dock=DockStyle.Fill,UseMnemonic=false,Text=I18n.Get("Modified or deleted files from other devices can keep older versions locally.", "3aa0193cd49c")};
        ServicesWindow.Row(grid,I18n.Get("Behaviour", "c135c89a4069"),note,4);
        var apply=MainWindow.Button(I18n.Get("Apply", "936378b371b9"),true);apply.DialogResult=DialogResult.OK;grid.Controls.Add(apply,1,5);dialog.AcceptButton=apply;
        void Enable(){keep.Enabled=mode.SelectedIndex==2;days.Enabled=bytes.Enabled=mode.SelectedIndex>0;}
        mode.SelectedIndexChanged+=(_,_)=>Enable();Enable();
        if(dialog.ShowDialog(this)!=DialogResult.OK)return;
        versioning=SyncthingVersionArchive.Normalize(new(modes[mode.SelectedIndex],(int)keep.Value,(int)days.Value,(long)bytes.Value*1048576));
        VersionCaption();
    }
    private void ShowVersions()
    {
        var selected=engine.SyncthingFolderViews().FirstOrDefault(item=>item.Folder==folder.Text&&
            item.Directory.Equals(directory.Text,StringComparison.OrdinalIgnoreCase));
        if(selected==null)throw new FormatException(I18n.Get("Select a stored synchronization folder.", "ecd406edd8e4"));
        using var dialog=new Form();
        ServicesWindow.Style(dialog,"Dateiversionen · "+selected.Folder,new Size(1040,520));
        dialog.FormBorderStyle=FormBorderStyle.Sizable;
        var list=new ListView{Dock=DockStyle.Fill,View=View.Details,FullRowSelect=true,MultiSelect=false,
            AccessibleName=I18n.Get("Archived syncthing file versions", "04bdcf363c3a")};
        foreach(var (label,width) in new[]{(I18n.Get("File", "e9028a569297"),370),("Archivdatum",140),("Bytes",110),(I18n.Get("Occurrence", "b9e3e176295d"),110),("SHA-256",260)})
            list.Columns.Add(label,width);
        var message=new Label{Dock=DockStyle.Bottom,Height=35,UseMnemonic=false,AccessibleName=I18n.Get("Status of file versions", "703d543a2db5")};
        var actions=Bar();actions.Dock=DockStyle.Bottom;
        Button restore=MainWindow.Button(I18n.Get("Restoration …", "71d5787bf470"),true),replace=MainWindow.Button(I18n.Get("Replace the original …", "53e8b6dd06b4")),
            remove=MainWindow.Button(I18n.Get("Remove the version …", "7527ccb6bf94")),close=MainWindow.Button(I18n.Get("Close", "b808f6e97075"));
        actions.Controls.AddRange([restore,replace,remove,close]);dialog.Controls.AddRange([list,message,actions]);dialog.CancelButton=close;
        using var stop=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        bool working=false;
        SyncthingVersionInfo? Chosen()=>list.SelectedItems.Cast<ListViewItem>().FirstOrDefault()?.Tag as SyncthingVersionInfo;
        void Render()
        {
            var previous=Chosen()?.Id;
            list.Items.Clear();
            var snapshot=engine.SyncthingVersions(selected.Id);
            foreach(var version in snapshot.Versions)
            {
                var row=new ListViewItem([version.Name,version.Archived.ToLocalTime().ToString("g"),version.Bytes.ToString("N0"),
                    version.Reason=="deleted"?I18n.Get("Deleted", "d375dc3548e0"):version.Reason=="replaced"?I18n.Get("Replaced", "d234c69d2315"):I18n.Get("Restoration", "066f4c983410"),version.Sha256]){Tag=version};
                list.Items.Add(row);if(version.Id==previous)row.Selected=true;
            }
            if(list.SelectedItems.Count==0&&list.Items.Count>0)list.Items[0].Selected=true;
            message.Text=$"{snapshot.Total} Dateiversion(en) · {snapshot.Bytes/1048576d:N1} MiB"+
                (snapshot.Unavailable>0?$" · {snapshot.Unavailable} Not legible":"");
        }
        async Task Change(bool delete,bool overwrite)
        {
            if(working||Chosen() is not {} version)return;
            try
            {
                var request=new SyncthingVersionRequest(selected.Id,version.Id,overwrite);
                var review=engine.PreviewSyncthingVersion(request,delete);
                if(!review.CanChange){message.Text=review.Issue??I18n.Get("The file version is locked.", "85759f70e375");return;}
                string question=delete?I18n.Get("The archived version of “”", "708c63b10637")+version.Name+I18n.Get("“Remove it for good?”", "68eef200056b"):
                    I18n.Get("The verified version after \"\"", "5f9fc34cf6de")+review.Target+"“Restore?”"+
                    (review.PreviousFile!=null?("\n" + I18n.Get("The previous file remains as “”", "2b4e3f5d650d"))+review.PreviousFile+I18n.Get("“In the common folder.”", "3485322475c4"):"");
                if(MessageBox.Show(dialog,question,"Dateiversion",MessageBoxButtons.YesNo,MessageBoxIcon.Question,
                    MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
                working=true;restore.Enabled=replace.Enabled=remove.Enabled=false;
                var confirmed=request with{Revision=review.Revision,Confirm=true};
                if(delete)await Task.Run(()=>engine.RemoveSyncthingVersion(confirmed,stop.Token),stop.Token);
                else await Task.Run(()=>engine.RestoreSyncthingVersion(confirmed,stop.Token),stop.Token);
                if(!dialog.IsDisposed){Render();message.Text=delete?I18n.Get("file version removed.", "ea08abf9e0d6"):I18n.Get("file version restored.", "7efdc62b96b0");}
            }
            catch(OperationCanceledException){if(!dialog.IsDisposed)message.Text=I18n.Get("The process is terminated.", "77ce6237bdfe");}
            catch(Exception error)when(error is not OutOfMemoryException)
            {if(!dialog.IsDisposed)message.Text=error is FormatException?error.Message:I18n.Get("The file version could not be changed.", "437d1c19f23c");}
            finally{working=false;if(!dialog.IsDisposed)restore.Enabled=replace.Enabled=remove.Enabled=true;}
        }
        restore.Click+=async(_,_)=>await Change(false,false);replace.Click+=async(_,_)=>await Change(false,true);
        remove.Click+=async(_,_)=>await Change(true,false);close.Click+=(_,_)=>dialog.Close();
        dialog.FormClosed+=(_,_)=>stop.Cancel();
        Render();dialog.ShowDialog(this);
    }
    private async Task Receive()
    {
        if(transferring||LocalUsers.Locked||LocalSessionGuard.Covered)return;transferring=true;RefreshView();
        try
        {
            if(selectedSession==null)return;var current=engine.SyncthingCurrent(selectedSession);if(current.Id==null)return;
            var files=receiving.CheckedItems.Cast<ListViewItem>().Select(item=>((SyncthingFile)item.Tag!).Name).ToArray();
            var request=new SyncthingReceiveRequest(current.Id,files);var review=engine.PreviewSyncthingReceive(request);
            if(Confirm(review.Files.Length+(" " + I18n.Get("Download files from the selected Syncthing device?", "8353fc2226b3"))))
                await engine.ReceiveSyncthing(request with{Confirm=true,Revision=review.Revision},lifetime.Token);
        }
        catch(OperationCanceledException){}
        catch(Exception error)when(error is not OutOfMemoryException){if(!IsDisposed)MessageBox.Show(this,I18n.Display(error.Message),"Syncthing");}
        finally{transferring=false;if(!IsDisposed)RefreshView();}
    }
    private void History()
    {
        using var dialog=new Form();ServicesWindow.Style(dialog,I18n.Get("Syncthing course", "3c0971d85f3e"),new Size(860,420));
        var list=new ListView{Dock=DockStyle.Fill,View=View.Details,FullRowSelect=true,AccessibleName=I18n.Get("Syncthing transmission history", "d32fe3897cf1")};
        list.Columns.Add(I18n.Get("Time", "74f24931f4dc"),145);list.Columns.Add(I18n.Get("Peer", "6d1e0765218a"),150);list.Columns.Add(I18n.Get("Folder", "33029ba1208b"),180);list.Columns.Add(I18n.Get("Direction", "73ea47c950ba"),95);list.Columns.Add("Status",145);list.Columns.Add(I18n.Get("Files", "09cce161bf4c"),70);list.Columns.Add("Wiederverwendete Bytes",160);
        list.Columns.Add(I18n.Get("Confirmed ways", "ab059e866fdc"),300);
        foreach(var entry in engine.SyncthingHistory())list.Items.Add(new ListViewItem([entry.Finished.ToLocalTime().ToString("g"),entry.Peer,entry.Folder,
            entry.Direction=="send"?I18n.Get("Send", "079bef4e232f"):I18n.Get("Receiving", "8e6e9ad4d24a"),entry.State,entry.Files.Length.ToString(),entry.ReusedBytes.ToString("N0"),
            string.Join(" · ",(entry.RoutesUsed??[]).Select(RouteLabel))]));
        dialog.Controls.Add(list);dialog.ShowDialog(this);
    }
    private async Task ClearPartial()
    {
        var request=new SyncthingPartialRequest(directory.Text,folder.Text,remoteId.Text,continuous.Checked);
        var review=engine.PreviewSyncthingPartial(request);
        if(review.Files.Length==0){status.Text=I18n.Get("No stored part files for this folder.", "49150c4f78c5");return;}
        if(!Confirm($"{review.Files.Length} {I18n.Get("MultiTunnelDL Part Files with", "97e324e3b734")} {review.Bytes:N0} Bytes in {review.Directory} {I18n.Get("Delete?", "4fec931467b6")}"))return;
        var result=await engine.ClearSyncthingPartial(request with{Revision=review.Revision,Confirm=true},lifetime.Token);
        if(!IsDisposed)MessageBox.Show(this,$"{result.Deleted} {I18n.Get("Partial files ·", "44dbb476d07e")} {result.Bytes:N0} {I18n.Get("Bytes released.", "ce5e5d3427d4")}"+
            (result.Issue!=null?"\n"+result.Issue:""),"Syncthing");
    }
    internal static string Describe(SyncthingStatus view)=>view.State switch
    {
        "indexing"=>"Dateiindex · "+view.Indexed+"/"+view.TotalLocal,"connecting"=>I18n.Get("Connection …", "d763d79afe32"),"listening"=>(I18n.Get("Wait for", "dac58e553286") + " ")+view.Peer,
        "reconnecting"=>(I18n.Get("Renewed connection attempt ·", "f1750f7e64d2") + " ")+Math.Max(0,(int)((view.NextRetry??DateTimeOffset.UtcNow)-DateTimeOffset.UtcNow).TotalSeconds)+" s",
        "connected"=>view.RemoteName+" · "+view.RemoteFiles+(" " + I18n.Get("Files ·", "ecc4b8a1c48d") + " ")+view.ReceivedFiles+" empfangen"+
            (view.Continuous?" · "+view.Conflicts+(" " + I18n.Get("Conflicts ·", "8a8041b2b360") + " ")+view.DeletedFiles+(" " + I18n.Get("Deletions ·", "aa20139f55c9") + " ")+view.IgnorePatterns+" Ausschlussmuster":""),_=>view.Issue??"Ready"
    };
    private void RefreshView()
    {
        if(IsDisposed||LocalUsers.Locked||LocalSessionGuard.Covered)return;
        try
        {
            RefreshSessions();
            var view=selectedSession==null?new SyncthingStatus():engine.SyncthingCurrent(selectedSession);
            bool active=view.State is "indexing" or "connecting" or "listening" or "connected" or "reconnecting";
            sessions.Enabled=!busy&&!transferring;
            start.Enabled=!active&&!busy;stop.Enabled=active&&!busy;create.Enabled=own.Text.Length==0&&!active;
            continuous.Enabled=!active&&!busy;deletes.Enabled=continuous.Checked&&!active&&!busy;
            folderMode.Enabled=continuous.Checked&&!active&&!busy;
            differences.Enabled=active&&!busy&&view.FolderMode is ("send-only" or "receive-only");
            reconnect.Enabled=!active&&!busy;announce.Enabled=listen.Checked&&!active&&!busy;resumePartial.Enabled=!active&&!busy&&(continuous.Checked||receive.Checked);
            sharePartial.Enabled=continuous.Checked&&folderMode.SelectedIndex==0&&!active&&!busy;
            routeOptions.Enabled=!listen.Checked&&!active&&!busy;
            partialFiles.Enabled=!active&&!busy&&directory.TextLength>0&&folder.TextLength>0;
            versionOptions.Enabled=continuous.Checked&&!active&&!busy;
            versionsButton.Enabled=!busy&&directory.TextLength>0&&folder.TextLength>0;
            saved.Enabled=!active&&!busy;receive.Enabled=!continuous.Checked&&!active&&!busy;
            sending.Enabled=!continuous.Checked&&!active&&!busy;
            status.Text=Describe(view)+(view.Receiving!=null?" · "+view.Receiving:"")+
                (view.ActiveRoute is {} currentRoute?" · "+RouteLabel(currentRoute):view.AttemptRoute is {} attemptRoute?" · "+RouteLabel(attemptRoute):"")+
                (view.RouteChanges>0?$" · {view.RouteChanges} Wegwechsel":"")+
                (view.BlockSources is {Length:>0} sources?" · "+sources.Length+(" " + I18n.Get("Block source(s) ·", "11292264ecfa") + " ")+sources.Sum(source=>source.TemporaryBytes).ToString("N0")+(" " + I18n.Get("B of partial sources", "de102bf0b561")):"")+
                (view.TemporaryBlocks>0?$" · {view.TemporaryFiles} Teildateien / {view.TemporaryBlocks} Blocks announced":"")+
                (view.PublishedTemporaryBlocks>0||view.TemporaryServedBytes>0?$" · {view.PublishedTemporaryBlocks} Sub-blocks released · {view.TemporaryServedBytes:N0} B sent":"")+
                (view.ReusedBytes>0?" · "+view.ReusedBytes.ToString("N0")+(" " + I18n.Get("B Reused locally", "22891ebba563")):"")+
                (view.VersionedFiles>0?$" · {view.VersionedFiles} Versions archived · {view.PrunedVersions} bereinigt":"")+
                (view.VersionIssue!=null?" · "+view.VersionIssue:"")+
                (view.LocalDivergences>0?$" · {view.LocalDivergences} local deviations":"")+
                (view.RemoteDifferences>0?$" · {view.RemoteDifferences} Distant deviations":"")+
                (view.Issue!=null&&active?" · "+view.Issue:"");
            SyncthingFile[] files=selectedSession==null?[]:engine.SyncthingFiles(selectedSession);
            string[] index=files.Select(file=>file.Name+"|"+file.Revision).ToArray();
            if(!previousIndex.SequenceEqual(index))
            {
                var checkedFiles=receiving.CheckedItems.Cast<ListViewItem>().Select(item=>((SyncthingFile)item.Tag!).Name).ToHashSet(StringComparer.Ordinal);
                receiving.BeginUpdate();receiving.Items.Clear();
                foreach(var file in files)receiving.Items.Add(new ListViewItem([file.Name,file.Bytes.ToString("N0"),file.Blocks.ToString(),file.Modified.ToLocalTime().ToString("g")])
                    {Tag=file,Checked=checkedFiles.Contains(file.Name)});
                receiving.EndUpdate();previousIndex=index;
            }
            download.Enabled=view.State=="connected"&&!view.Continuous&&!transferring&&files.Length>0;
            progress.Value=view.CurrentTotal>0?(int)Math.Clamp(view.CurrentBytes*1000d/view.CurrentTotal,0,1000):0;
        }
        catch(Exception error)when(error is not OutOfMemoryException){status.Text=I18n.Display(error.Message);}
    }
    private void RefreshSessions()
    {
        if(IsDisposed)return;
        var choices=new[]{new SessionChoice(null,I18n.Get("Setting up a new connection", "d9ce503a622c"))}.Concat(engine.SyncthingSessions()
            .Select(view=>new SessionChoice(view.Id,(view.RemoteName??view.Peer??I18n.Get("Device", "b32db78620d9"))+" · "+view.Folder+
                (view.State=="closed"?(" " + I18n.Get("· Finished", "b59b16f11e43")):"")))).ToArray();
        if(!choices.Any(choice=>choice.Id==selectedSession))selectedSession=null;
        bool same=sessions.Items.Cast<SessionChoice>().Select(choice=>(choice.Id,choice.Label))
            .SequenceEqual(choices.Select(choice=>(choice.Id,choice.Label)));
        if(same&&(sessions.SelectedItem as SessionChoice)?.Id==selectedSession)return;
        changingSessions=true;
        try
        {
            if(!same){sessions.Items.Clear();sessions.Items.AddRange(choices);}
            sessions.SelectedIndex=Array.FindIndex(choices,choice=>choice.Id==selectedSession);
        }
        finally{changingSessions=false;}
    }
}
