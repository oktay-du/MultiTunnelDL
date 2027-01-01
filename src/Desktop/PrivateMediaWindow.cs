using MultiTunnelDL.Core;

internal sealed class PrivateMediaWindow:Form
{
    private sealed record AdapterChoice(LocalLinkAdapter Adapter)
    {public override string ToString()=>Adapter.Name+" · "+Adapter.Address;}
    private sealed record ProfileChoice(PrivateMediaProfileView Profile)
    {public override string ToString()=>Profile.Name+" · "+Profile.Kind.ToUpperInvariant()+" · "+Profile.Peer;}
    private sealed record ActionChoice(string Id,string Name,string Input="",int Minimum=0,int Maximum=100)
    {public override string ToString()=>Name;}
    private sealed record ValueChoice(string Id,string Name){public override string ToString()=>Name;}
    private readonly Engine engine;
    private readonly WindowsDirectEndpoint? endpoint;
    private readonly PrivateMediaDiscovered? discovered;
    private readonly string? preferredKind;
    private readonly ComboBox profiles=new(){DropDownStyle=ComboBoxStyle.DropDownList,Width=350,AccessibleName=I18n.Get("Local media device profile", "c2dae6530852")};
    private readonly TextBox path=new(){Width=250,PlaceholderText=I18n.Get("Library or folder", "2e9ae850d2bf"),AccessibleName=I18n.Get("Library path", "c02af7910d40")};
    private readonly TextBox query=new(){Width=210,PlaceholderText=I18n.Get("Title, Artist, Album", "128123d52987"),AccessibleName=I18n.Get("Searching for a library", "7ab6ef4d8a47")};
    private readonly ListView rows=new(){Dock=DockStyle.Fill,View=View.Details,FullRowSelect=true,HideSelection=false,MultiSelect=false,AccessibleName=I18n.Get("Media equipment Library and queue", "68836a7f6c25")};
    private readonly ComboBox actions=new(){DropDownStyle=ComboBoxStyle.DropDownList,Width=250,AccessibleName=I18n.Get("Media action", "4b80d3978cb3")};
    private readonly ComboBox choice=new(){DropDownStyle=ComboBoxStyle.DropDownList,Width=250,AccessibleName=I18n.Get("Media action target", "42dd97856d72")};
    private readonly TextBox text=new(){Width=250,AccessibleName=I18n.Get("New name", "57673cd44378")};
    private readonly NumericUpDown amount=new(){Width=95,AccessibleName=I18n.Get("Media Action Value", "e79c1384ea26")};
    private readonly CheckBox enabled=new(){Text=I18n.Get("Activation", "cfc694292805"),AutoSize=true,AccessibleName=I18n.Get("Activating media action", "f2547a7cbe76")};
    private readonly Label status=new(){AutoSize=true,UseMnemonic=false,AccessibleName=I18n.Get("Playback status", "2516bd0c092c")};
    private readonly Label transfer=new(){AutoSize=true,UseMnemonic=false,AccessibleName=I18n.Get("Music Download Status", "06a0b156bf67")};
    private readonly ProgressBar progress=new(){Dock=DockStyle.Fill,Maximum=1000,AccessibleName=I18n.Get("Music Download Progression", "69b5d767fbb5")};
    private readonly Button browse=MainWindow.Button("Laden …",true),apply=MainWindow.Button(I18n.Get("Exporters …", "0fbfd8d4bc44"),true),
        download=MainWindow.Button(I18n.Get("Download …", "76937330d357")),cancel=MainWindow.Button(I18n.Get("Cancel download", "15c3d8c5349a")),
        snapListen=MainWindow.Button(I18n.Get("Listen to Snapcast here …", "e7fad5344826")),snapStop=MainWindow.Button(I18n.Get("Stop audio", "2c27bfd0d698")),dacpPair=MainWindow.Button(I18n.Get("DACP couple …", "37de481d1324")),
        playLocal=MainWindow.Button(I18n.Get("Repeat here …", "efddbd623017"),true),cover=MainWindow.Button(I18n.Get("Show the cover …", "92c25616893d"));
    private readonly Label snapStatus=new(){AutoSize=true,UseMnemonic=false,AccessibleName=I18n.Get("Snapcast audio output and time synchronization", "8dc9a6ada644")};
    private readonly CancellationTokenSource lifetime=new();
    private readonly System.Windows.Forms.Timer timer=new(){Interval=400};
    private PrivateMediaView? current;
    private bool busy,changing;
    internal PrivateMediaWindow(Engine engine,string? kind=null,WindowsDirectEndpoint? endpoint=null,PrivateMediaDiscovered? discovered=null,
        PrivateMediaView? initialView=null,string? initialRow=null)
    {
        this.engine=engine;preferredKind=kind;this.endpoint=endpoint;this.discovered=discovered;
        ServicesWindow.Style(this,I18n.Get("Local media equipment", "3506d9024733"),new Size(1110,680));MinimumSize=new Size(700,470);
        var layout=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=1,RowCount=8,Padding=new Padding(9)};
        for(int i=0;i<8;i++)layout.RowStyles.Add(new RowStyle(i==2?SizeType.Percent:SizeType.AutoSize,i==2?100:0));
        layout.Controls.Add(Bar(profiles,Button(I18n.Get("Add …", "cb286ffb32e4"),()=>_ = Run(()=>Edit(false))),Button(I18n.Get("Edit …", "92b34c61f484"),()=>_ = Run(()=>Edit(true))),Button(I18n.Get("Remove …", "ffcb437988b3"),Forget),browse),0,0);
        layout.Controls.Add(Bar(path,query,Button(I18n.Get("Starting page", "e04d24c52b3d"),()=>{path.Clear();query.Clear();_ = Run(Browse);}),status),0,1);
        rows.Columns.Add(I18n.Get("Title or device", "2a48d3cbf5fd"),320);rows.Columns.Add(I18n.Get("Type", "1b024183cb33"),105);rows.Columns.Add("Details",245);rows.Columns.Add("Status",120);rows.Columns.Add("Ton",95);
        rows.Columns.Add("Interpret / Album",220);layout.Controls.Add(rows,0,2);
        layout.Controls.Add(Bar(actions,choice,text,amount,enabled,apply,download,playLocal,cover,dacpPair),0,3);
        layout.Controls.Add(Bar(transfer,cancel),0,4);layout.Controls.Add(progress,0,5);
        layout.Controls.Add(Bar(snapListen,snapStop,EditorButton("Snapcast Mehrraum …",async ()=>
        {
            using var broadcast=new SnapcastBroadcastWindow(engine);await SettingsNavigator.Edit(this,broadcast);
        }),EditorButton(I18n.Get("Local LMS player …", "183d9d397fc8"),async ()=>
        {
            var selected=(profiles.SelectedItem as ProfileChoice)?.Profile;
            using var player=new SlimProtoWindow(engine,selected?.Kind=="lms"?selected.Id:null);await SettingsNavigator.Edit(this,player);
        }),EditorButton("SoundBridge Audio …",async ()=>
        {
            var selected=(profiles.SelectedItem as ProfileChoice)?.Profile;
            using var audio=new SoundBridgeOfferWindow(engine,selected?.Kind=="soundbridge"?selected.Id:null);await SettingsNavigator.Edit(this,audio);
        }),EditorButton(I18n.Get("Release music library …", "1d8ebb949a05"),async ()=>
        {
            using var library=new DaapLibraryWindow(engine,endpoint);await SettingsNavigator.Edit(this,library);
        }),snapStatus),0,6);
        layout.Controls.Add(new Label{AutoSize=true,Text="Snapcast · DAAP · MPD · DACP · Roku ECP · SoundBridge · Sonos · Lyrion",AccessibleName=I18n.Get("Available media protocols", "71c96fbb1e62")},0,7);
        Controls.Add(layout);
        profiles.SelectedIndexChanged+=(_,_)=>{if(!changing){current=null;rows.Items.Clear();path.Clear();query.Clear();RefreshActions();}};
        browse.Click+=async(_,_)=>await Run(Browse);
        rows.SelectedIndexChanged+=(_,_)=>RefreshActions();
        rows.DoubleClick+=async(_,_)=>await Run(OpenSelected);
        actions.SelectedIndexChanged+=(_,_)=>ConfigureAction();
        apply.Click+=async(_,_)=>await Run(Apply);download.Click+=(_,_)=>Safe(Download);
        cancel.Click+=(_,_)=>Safe(()=>{var value=engine.PrivateMediaDownloadCurrent();if(value.Id!=null&&Confirm(I18n.Get("Cancel music download?", "85e2193d855f")))engine.StopPrivateMediaDownload(new(value.Id,true));});
        snapListen.Click+=(_,_)=>Safe(Listen);
        snapStop.Click+=(_,_)=>Safe(()=>{var value=engine.SnapcastListenCurrent();if(value.Id!=null&&Confirm(I18n.Get("Stop Snapcast Audio?", "d3be9644600b")))engine.StopSnapcastListen(new(value.Id,true));});
        dacpPair.Click+=async(_,_)=>await Run(PairDacp);
        playLocal.Click+=(_,_)=>Safe(PlayDaap);
        cover.Click+=async(_,_)=>await Run(Cover);
        path.KeyDown+=async(_,e)=>{if(e.KeyCode==Keys.Enter){e.SuppressKeyPress=true;await Run(Browse);}};
        query.KeyDown+=async(_,e)=>{if(e.KeyCode==Keys.Enter){e.SuppressKeyPress=true;await Run(Browse);}};
        Profiles(initialView?.Profile);
        if(initialView!=null&&(profiles.SelectedItem as ProfileChoice)?.Profile.Id==initialView.Profile)
        {
            Render(initialView);
            foreach(ListViewItem item in rows.Items)
                if(item.Tag is PrivateMediaRow row&&row.Id==initialRow){item.Selected=true;item.Focused=true;break;}
        }
        else if(initialView!=null)
        {
            profiles.SelectedIndex=-1;
            status.Text=I18n.Get("The selected library has been removed.", "d64dd6259760");
        }
        RefreshActions();timer.Tick+=(_,_)=>RefreshTransfer();timer.Start();RefreshTransfer();
        FormClosed+=(_,_)=>{timer.Stop();timer.Dispose();lifetime.Cancel();lifetime.Dispose();};
        if(discovered!=null)Shown+=(_,_)=>Safe(()=>_ = Run(()=>Edit(false)));
    }
    private static FlowLayoutPanel Bar(params Control[] controls)
    {var bar=new FlowLayoutPanel{Dock=DockStyle.Fill,AutoSize=true,WrapContents=true};bar.Controls.AddRange(controls);return bar;}
    private Button EditorButton(string caption,Func<Task> action)
    {var button=MainWindow.Button(caption);button.Click+=async(_,_)=>await Run(action);return button;}
    private Button Button(string caption,Action action)
    {var button=MainWindow.Button(caption);button.Click+=(_,_)=>Safe(action);return button;}
    private bool Unlocked()=>!LocalUsers.Locked&&!LocalSessionGuard.Covered;
    private bool Confirm(string question)=>Unlocked()&&MessageBox.Show(this,question,"Local media equipment",MessageBoxButtons.YesNo,MessageBoxIcon.Question)==DialogResult.Yes;
    private void Safe(Action action)
    {
        if(busy||!Unlocked())return;
        try{action();}catch(Exception error)when(error is not OutOfMemoryException){MessageBox.Show(this,I18n.Display(error.Message),I18n.Get("Local media equipment", "3506d9024733"));}
        RefreshActions();
    }
    private async Task Run(Func<Task> action)
    {
        if(busy||!Unlocked())return;busy=true;browse.Enabled=apply.Enabled=download.Enabled=playLocal.Enabled=dacpPair.Enabled=false;
        try{await action();}catch(OperationCanceledException){}
        catch(Exception error)when(error is not OutOfMemoryException){if(!IsDisposed)MessageBox.Show(this,I18n.Display(error.Message),I18n.Get("Local media equipment", "3506d9024733"));}
        finally{busy=false;if(!IsDisposed)RefreshActions();}
    }
    private PrivateMediaProfileView Profile()=>((ProfileChoice?)profiles.SelectedItem)?.Profile??throw new FormatException(I18n.Get("Select a media device.", "d6e319e9a641"));
    private PrivateMediaRow? Selected()=>rows.SelectedItems.Count==1?rows.SelectedItems[0].Tag as PrivateMediaRow:null;
    private void Profiles(string? id=null)
    {
        id??=(profiles.SelectedItem as ProfileChoice)?.Profile.Id;changing=true;
        try
        {
            profiles.Items.Clear();
            foreach(var entry in engine.PrivateMediaProfiles())profiles.Items.Add(new ProfileChoice(entry));
            if(profiles.Items.Count>0)profiles.SelectedIndex=0;
            for(int i=0;i<profiles.Items.Count;i++)if(profiles.Items[i] is ProfileChoice entry&&(id!=null?entry.Profile.Id==id:entry.Profile.Kind==preferredKind))
            {profiles.SelectedIndex=i;break;}
        }
        finally{changing=false;}
        current=null;rows.Items.Clear();path.Clear();query.Clear();
    }
    private async Task Edit(bool edit)
    {
        var previous=edit?Profile():null;
        using var dialog=new Form();ServicesWindow.Style(dialog,I18n.Get("Setting up media device", "db03210f5b97"),new Size(705,455));
        var grid=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=2,RowCount=11,Padding=new Padding(10),AutoScroll=true};
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,175));grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
        void Row(int i,string label,Control field){grid.Controls.Add(new Label{Text=label,AutoSize=true,Anchor=AnchorStyles.Left},0,i);grid.Controls.Add(field,1,i);}
        var kinds=new ComboBox{Dock=DockStyle.Fill,DropDownStyle=ComboBoxStyle.DropDownList,AccessibleName=I18n.Get("Protocol", "9c8cc5cff19d")};
        kinds.Items.AddRange(["snapcast","daap","mpd","dacp","roku","soundbridge","sonos","lms"]);kinds.SelectedItem=previous?.Kind??discovered?.Kind??preferredKind??"snapcast";
        var name=new TextBox{Dock=DockStyle.Fill,Text=previous?.Name??discovered?.Name??"",AccessibleName=I18n.Get("Device name", "a3865c570e51")};
        var network=new ComboBox{Dock=DockStyle.Fill,DropDownStyle=ComboBoxStyle.DropDownList,AccessibleName=I18n.Get("Private network adapter", "7aab1a096569")};
        if(!OfflineTestGuard.IsSealed)
            foreach(var adapter in Engine.DeviceLinkAdapters())network.Items.Add(new AdapterChoice(adapter));
        if(network.Items.Count>0)network.SelectedIndex=0;
        else network.Enabled=false;
        for(int i=0;i<network.Items.Count;i++)if(network.Items[i] is AdapterChoice entry&&
            (previous!=null&&entry.Adapter.Id==previous.AdapterId&&entry.Adapter.Address==previous.Adapter||
             previous==null&&discovered!=null&&entry.Adapter.Id==discovered.AdapterId&&entry.Adapter.Address==discovered.Adapter||
             previous==null&&discovered==null&&endpoint!=null&&entry.Adapter.Id==endpoint.AdapterId&&entry.Adapter.Address==endpoint.Adapter))
        {network.SelectedIndex=i;break;}
        var address=new TextBox{Dock=DockStyle.Fill,Text=previous?.Peer??discovered?.Peer??endpoint?.Peer??"",AccessibleName=I18n.Get("Private Device IP", "b204a38270e1")};
        var port=new NumericUpDown{Minimum=1,Maximum=65535,Dock=DockStyle.Left,AccessibleName="Medienport"};
        int Default(string kind)=>kind switch{"snapcast"=>1705,"mpd"=>6600,"roku"=>8060,"soundbridge"=>5555,"sonos"=>1400,"lms"=>9000,_=>3689};
        port.Value=previous?.Port??discovered?.Port??Default((string)kinds.SelectedItem!);
        var password=new TextBox{Dock=DockStyle.Fill,UseSystemPasswordChar=true,PlaceholderText=previous?.HasPassword==true?
            I18n.Get("Stored password", "9482e26dc8d5"):discovered?.Security=="password"?I18n.Get("Announced library password", "edff694c6697"):"Optional",AccessibleName=I18n.Get("Media password", "8352edd2775c")};
        var pairing=new TextBox{Dock=DockStyle.Fill,UseSystemPasswordChar=true,PlaceholderText=previous?.Paired==true?I18n.Get("Memory of the interconnection ID", "8c462cdd538a"):I18n.Get("Optional, 16 Hex characters", "9947bd872eb0"),AccessibleName=I18n.Get("Existing DACP Coupling ID", "259fcc341ada")};
        var username=new TextBox{Dock=DockStyle.Fill,Text=previous?.Username??"",AccessibleName=I18n.Get("LMS username", "98434bf26f5b")};
        var clear=new CheckBox{Text=I18n.Get("Delete stored access data", "163f629fb5a7"),AutoSize=true};
        var plain=new CheckBox{Text=I18n.Get("Allow local unencrypted protocol", "bc9e1109c26e"),Checked=previous?.Plain??false,AutoSize=true};
        var discover=MainWindow.Button(I18n.Get("Finding equipment …", "fd958fbdbb73"));
        discover.Click+=async(_,_)=> 
        {
            if(!Unlocked()||network.SelectedItem is not AdapterChoice adapter)return;
            string wanted=(string)kinds.SelectedItem!;
            if(!Confirm((I18n.Get("Six seconds after", "79ba0415775e") + " ")+wanted.ToUpperInvariant()+(I18n.Get("-Appliances on", "5e850b365932") + " ")+adapter.Adapter.Name+(" " + I18n.Get("Searching?", "9bb6ec0648c3"))))return;
            discover.Enabled=false;
            using var cancel=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
            FormClosedEventHandler closed=(_,_)=>cancel.Cancel();dialog.FormClosed+=closed;
            try
            {
                var found=await engine.DiscoverPrivateMedia(new(adapter.Adapter.Address,wanted,6,adapter.Adapter.Id,true),cancel.Token);
                if(dialog.IsDisposed)return;
                if(found.Length==0){MessageBox.Show(dialog,I18n.Get("No suitable device announcement was found.", "aefa265dbb7e"),I18n.Get("Local media equipment", "3506d9024733"));return;}
                using var picker=new Form();ServicesWindow.Style(picker,I18n.Get("Select media device", "82309de2b7a0"),new Size(650,350));
                var list=new ListView{Dock=DockStyle.Fill,View=View.Details,FullRowSelect=true,MultiSelect=false,AccessibleName=I18n.Get("Found local media equipment", "b5bb98415fe3")};
                list.Columns.Add(I18n.Get("Device", "b32db78620d9"),260);list.Columns.Add(I18n.Get("IP and port", "f76fb51d6209"),190);list.Columns.Add(I18n.Get("Protocol", "9c8cc5cff19d"),170);
                foreach(var item in found)list.Items.Add(new ListViewItem([item.Name,item.Peer+":"+item.Port,
                    item.Service+(item.Security=="password"?(" " + I18n.Get("· Password", "97dce6c2e75a")):"")]){Tag=item});
                var use=MainWindow.Button(I18n.Get("Select", "0bf1eddb22bf"),true);use.Dock=DockStyle.Bottom;use.DialogResult=DialogResult.OK;use.Enabled=false;
                list.SelectedIndexChanged+=(_,_)=>use.Enabled=list.SelectedItems.Count==1;
                list.DoubleClick+=(_,_)=>{if(use.Enabled)picker.DialogResult=DialogResult.OK;};
                picker.Controls.Add(list);picker.Controls.Add(use);picker.AcceptButton=use;
                if(await SettingsNavigator.Edit(dialog,picker)==DialogResult.OK&&list.SelectedItems.Count==1&&list.SelectedItems[0].Tag is PrivateMediaDiscovered selected)
                {
                    address.Text=selected.Peer;port.Value=selected.Port;if(name.TextLength==0)name.Text=selected.Name;
                    if(selected.Kind=="daap")password.PlaceholderText=selected.Security=="password"?I18n.Get("Announced library password", "edff694c6697"):"Optional";
                }
            }
            catch(OperationCanceledException){}
            catch(Exception error)when(error is not OutOfMemoryException){if(!dialog.IsDisposed)MessageBox.Show(dialog,error.Message,I18n.Get("Local media equipment", "3506d9024733"));}
            finally{dialog.FormClosed-=closed;if(!dialog.IsDisposed)discover.Enabled=true;}
        };
        void Options()
        {
            string kind=(string)kinds.SelectedItem!;password.Enabled=kind is "mpd" or "daap" or "dacp" or "lms";pairing.Enabled=kind=="dacp";username.Enabled=kind=="lms";
        }
        kinds.SelectedIndexChanged+=(_,_)=>{port.Value=Default((string)kinds.SelectedItem!);Options();};Options();
        var addressRow=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=2,AutoSize=true};
        addressRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));addressRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        addressRow.Controls.Add(address,0,0);addressRow.Controls.Add(discover,1,0);
        Row(0,I18n.Get("Protocol", "9c8cc5cff19d"),kinds);Row(1,"Name",name);Row(2,"Adapter",network);Row(3,I18n.Get("Peer", "6d1e0765218a"),addressRow);Row(4,"Port",port);
        Row(5,I18n.Get("LMS username", "98434bf26f5b"),username);Row(6,I18n.Get("Password", "a36c101570cc"),password);Row(7,I18n.Get("DACP coupling ID", "7bc08b9ab9e1"),pairing);Row(8,I18n.Get("Access data", "3d918acdf262"),clear);Row(9,I18n.Get("Connection", "036781f17340"),plain);
        var save=MainWindow.Button(I18n.Get("Save", "f6b2ff39f540"),true);save.DialogResult=DialogResult.OK;
        var close=MainWindow.Button(I18n.Get("Cancel", "f7ff1178af20"));close.DialogResult=DialogResult.Cancel;Row(10,"",Bar(save,close));
        dialog.Controls.Add(grid);dialog.AcceptButton=save;dialog.CancelButton=close;
        if(await SettingsNavigator.Edit(this,dialog)!=DialogResult.OK)return;
        if(network.SelectedItem is not AdapterChoice selected)throw new FormatException(I18n.Get("Select network adapters.", "7b56ccb249a6"));
        string service=(string)kinds.SelectedItem!;
        var value=engine.SavePrivateMediaProfile(new(name.Text,service,selected.Adapter.Address,address.Text.Trim(),(int)port.Value,
            selected.Adapter.Id,clear.Checked?"":password.TextLength>0?password.Text:null,plain.Checked,
            clear.Checked?"":pairing.TextLength>0?pairing.Text:null,previous?.Id,true,clear.Checked?"":username.Text));
        Profiles(value.Id);
    }
    private void Forget()
    {var profile=Profile();if(Confirm((I18n.Get("Media device profile", "acfa65e53832") + " ")+profile.Name+(" " + I18n.Get("Remove?", "abca84ec5316")))){engine.ForgetPrivateMediaProfile(new(profile.Id,true));Profiles();}}
    private async Task Browse()
    {
        var profile=Profile();
        if(!Confirm((I18n.Get("Status or library of", "6d8b5eea66d8") + " ")+profile.Name+" ("+profile.Peer+I18n.Get(") Retrieve?", "16f6d9dab84c")))return;
        var result=await engine.BrowsePrivateMedia(new(profile.Id,path.Text,query.Text,true),lifetime.Token);
        Render(result);
    }
    private async Task OpenSelected()
    {
        if(current==null||Selected() is not {} row)return;
        if(current.Kind=="daap"&&row.Type is "database" or "playlist" or "page" or "browse" or "browse-value")
        {
            path.Text=row.Detail??"";
            if(row.Type is "browse" or "browse-value")query.Clear();
            await Browse();
        }
        else if(current.Kind=="mpd"&&row.Type=="directory"){path.Text=row.Id;query.Clear();await Browse();}
        else if(current.Kind=="soundbridge"&&row.Type is "rcpnav" or "rcppage" or "rcpfilter" or "rcpplaylist")
        {
            path.Text=row.Parent??"";
            if(row.Type!="rcppage")query.Clear();
            await Browse();
        }
        else if(current.Kind=="sonos"&&row.Type is "sonos-nav" or "sonos-folder")
        {
            path.Text=row.Parent??"";query.Clear();await Browse();
        }
        else if(current.Kind=="lms"&&row.Type is "lms-player" or "lms-nav" or "lms-page" or "lms-artist" or "lms-album" or "lms-genre" or "lms-playlist" or "lms-favorite-folder")
        {
            path.Text=row.Parent??"";
            if(row.Type!="lms-page")query.Clear();
            await Browse();
        }
    }
    private void Render(PrivateMediaView view)
    {
        if(IsDisposed)return;current=view;path.Text=view.Path??"";query.Text=view.Query??"";
        rows.BeginUpdate();
        try
        {
            rows.Items.Clear();
            foreach(var row in view.Rows)
            {
                string volume=row.Volume.HasValue?row.Volume.Value+"%":"";
                if(row.Muted==true)volume+=(" " + I18n.Get("· mute", "60c2ca9dd0d6"));
                string detail=row.Detail??row.Parent??"";
                if(row.Bytes is >0)detail+=" · "+row.Bytes.Value.ToString("N0")+" Bytes";
                if(row.Year is >0)detail+=" · "+row.Year;
                if(!string.IsNullOrWhiteSpace(row.Genre))detail+=" · "+row.Genre;
                var item=new ListViewItem([row.Name,row.Type,detail,row.State??"",volume,
                    string.Join(" · ",new[]{row.Artist,row.Album}.Where(value=>!string.IsNullOrEmpty(value)))]){Tag=row};
                if(row.Id==view.Current)item.Text="▶ "+row.Name;rows.Items.Add(item);
            }
        }
        finally{rows.EndUpdate();}
        status.Text=StateName(view.State)+(view.Volume.HasValue?" · "+view.Volume.Value+"%":"")+(view.Version==null?"":" · "+view.Version);
        RefreshActions();
    }
    private void RefreshActions()
    {
        if(IsDisposed||!Unlocked())return;
        var row=Selected();string? kind=(profiles.SelectedItem as ProfileChoice)?.Profile.Kind;
        browse.Enabled=!busy&&profiles.SelectedItem!=null;query.Enabled=!busy&&(kind is "mpd" or "daap" or "soundbridge" or "lms");
        path.Enabled=query.Enabled||!busy&&kind=="sonos";
        query.PlaceholderText=kind=="daap"?I18n.Get("Title, artist, album, genre", "8e75fc4c8f2c"):I18n.Get("Title, Artist, Album", "128123d52987");
        string? old=(actions.SelectedItem as ActionChoice)?.Id;actions.Items.Clear();
        void Add(string id,string label,string input="",int minimum=0,int maximum=100)=>actions.Items.Add(new ActionChoice(id,label,input,minimum,maximum));
        void Playback(){Add("play",I18n.Get("Reproduction", "fe71cf7b64a0"));Add("pause","Pause");Add("stop",I18n.Get("Stop", "268829685bf7"));Add("next",I18n.Get("Next", "1e14bdf34c3b"));Add("previous",I18n.Get("Back", "548611ce58f7"));Add("seek","Position (Sek.)","number",0,86400);}
        if(current!=null)
        {
            switch(kind)
            {
                case "snapcast":
                    if(row?.Type=="client"){Add("volume",I18n.Get("Volume", "3d1236b60cb9"),"number");Add("mute",I18n.Get("Muting", "6c04c292a0ac"),"bool");Add("latency",I18n.Get("Latency (ms)", "ee8a80c9aace"),"number",-1000,1000);Add("client-name",I18n.Get("Device name", "a3865c570e51"),"text");}
                    else if(row?.Type=="group"){Add("group-mute",I18n.Get("Mute group", "5f8f8f82b500"),"bool");Add("group-name","Gruppenname","text");
                        Add("group-stream",I18n.Get("Select Source", "030022ae9397"),"stream");Add("group-add-client",I18n.Get("Add device to group", "98222cef627f"),"client");}
                    else if(row?.Type=="stream")Playback();
                    break;
                case "mpd":
                    Playback();Add("resume",I18n.Get("Resume", "76f6db6d9811"));Add("volume",I18n.Get("Volume", "3d1236b60cb9"),"number");
                    Add("repeat",I18n.Get("Retry", "e0ef009b5456"),"bool");Add("random","Zufallswiedergabe","bool");Add("single",I18n.Get("Individual titles", "0137e24cd4d5"),"bool");Add("consume",I18n.Get("Remove title after playback", "2451e21648ee"),"bool");
                    if(row?.Type=="file")Add("add",I18n.Get("Add to the queue", "fe6d222aa9ea"));
                    if(row?.Type=="playlist")Add("load-playlist","Wiedergabeliste laden");
                    if(row?.Type=="queue")Add("remove",I18n.Get("Remove from queue", "a7ac3ac18b94"));
                    break;
                case "dacp":
                    Playback();Add("resume",I18n.Get("Resume", "76f6db6d9811"));Add("volume",I18n.Get("Volume", "3d1236b60cb9"),"number");
                    Add("repeat",I18n.Get("Retry", "e0ef009b5456"),"bool");Add("random","Zufallswiedergabe","bool");
                    if(row?.Type=="speaker"){Add("speaker",I18n.Get("Select the speaker", "79b71d1452db"),"bool");Add("speaker-volume",I18n.Get("Loudspeaker volume", "85677daae76b"),"number");}
                    break;
                case "roku":Add("key","Remote control","roku");if(row?.Type=="app")Add("launch","Opening the App");break;
                case "soundbridge":
                    Add("play",I18n.Get("Reproduction", "fe71cf7b64a0"));Add("pause","Pause");Add("stop",I18n.Get("Stop", "268829685bf7"));Add("next",I18n.Get("Next", "1e14bdf34c3b"));Add("previous",I18n.Get("Back", "548611ce58f7"));
                    Add("volume",I18n.Get("Volume", "3d1236b60cb9"),"number");Add("random","Zufallswiedergabe","bool");
                    Add("repeat",I18n.Get("Repeat the list", "1c0c584a7e02"),"bool");Add("single",I18n.Get("Repeat individual titles", "ccead2b1add4"),"bool");
                    if(row?.Type=="rcpserver")Add("connect-server",I18n.Get("Connecting Music Servers", "1622472fa54e"));
                    Add("disconnect-server",I18n.Get("Separate music servers", "9057b25023a5"));
                    if(row?.Type=="rcpsong"){Add("add",I18n.Get("Add to the queue", "fe6d222aa9ea"));Add("play-one",I18n.Get("Playing individual titles and replacing queue", "e371e4a538f9"));Add("play-list",I18n.Get("Play the list from here and replace the queue", "61bbe16d5e33"));}
                    if(row?.Type=="rcpqueue"){Add("play-index",I18n.Get("Playing titles", "bf1828bd2091"));Add("remove",I18n.Get("Remove title", "2db726125205"));}
                    if(row?.Type=="rcppreset")Add("play-preset",I18n.Get("Playing Favorite", "757f16523b22"));
                    if(current.Path?.StartsWith("queue",StringComparison.Ordinal)==true)Add("clear","Empty queue");
                    break;
                case "sonos":
                    var self=current.Rows.FirstOrDefault(item=>item.Type=="sonos-self");
                    if(self==null)break;
                    if(row==null||row.Type=="sonos-self")
                    {
                        if(self.Volume.HasValue)Add("volume",I18n.Get("Loudspeaker volume", "85677daae76b"),"number");
                        if(self.Muted.HasValue)Add("mute",I18n.Get("Mute loudspeakers", "febfe8d2446b"),"bool");
                        if(self.State=="member")Add("leave-group",I18n.Get("Group leaving", "62b25f1eee17"));
                    }
                    if(row is {Type:"sonos-group",State:"available"})Add("join-group",I18n.Get("Add this speaker to the group", "14763f573e88"));
                    if(row is {Type:"sonos-group",State:"current"})
                    {
                        if(row.Volume.HasValue)Add("group-volume",I18n.Get("Group volume", "eb12620f23da"),"number");
                        if(row.Muted.HasValue)Add("group-mute",I18n.Get("Mute group", "5f8f8f82b500"),"bool");
                        if(self.State=="member")Add("leave-group",I18n.Get("Group leaving", "62b25f1eee17"));
                    }
                    if(self.State=="coordinator"&&(row==null||row.Type=="sonos-self"||row.Type=="sonos-settings"||
                        row.Type=="sonos-group"&&row.State=="current"))
                    {
                        Playback();Add("play-mode","Wiedergabemodus","sonos-mode");Add("crossfade",I18n.Get("Overlapping", "aab5f4935e3a"),"bool");
                    }
                    if(self.State=="coordinator"&&row?.Type=="sonos-queue")
                    {Add("play-index",I18n.Get("Playing titles", "bf1828bd2091"));Add("remove",I18n.Get("Remove title", "2db726125205"));}
                    if(self.State=="coordinator"&&row?.Type=="sonos-track")
                    {Add("add",I18n.Get("Add to the queue", "fe6d222aa9ea"));Add("play-item",I18n.Get("Directly reproduce titles", "d609fd6fa425"));}
                    if(self.State=="coordinator"&&current.Rows.Any(item=>item.Type=="sonos-page"&&item.Detail=="Q:0"))
                        Add("clear-queue",I18n.Get("Empty queue", "616fd00161aa"));
                    break;
                case "lms":
                    if(row?.Type is "lms-player" or "lms-settings")
                    {
                        Playback();Add("volume",I18n.Get("Volume", "3d1236b60cb9"),"number");Add("mute",I18n.Get("Muting", "6c04c292a0ac"),"bool");
                        Add("power",I18n.Get("Playing Players", "b704ae490a3e"),"bool");Add("sleep","Schlaftimer (Sek.)","number",0,86400);
                        Add("repeat",I18n.Get("Repeat", "899f808d595f"),"lms-repeat");Add("random","Zufallswiedergabe","lms-shuffle");
                        Add("unsync",I18n.Get("Ending Synchronization", "ee20a9a137e0"));
                        if(current.Rows.Count(item=>item.Type=="lms-player")>1)Add("sync",I18n.Get("Synchronize second players", "015b450bdc8a"),"lms-player");
                        if(row.Type=="lms-settings")Add("clear-queue",I18n.Get("Empty queue", "616fd00161aa"));
                    }
                    if(row?.Type=="lms-queue")
                    {Add("play-index",I18n.Get("Playing titles", "bf1828bd2091"));Add("remove",I18n.Get("Remove title", "2db726125205"));Add("move",I18n.Get("Move titles (index from 0)", "010e5d446a9f"),"number",0,10000000);}
                    if((row?.Type is "lms-track" or "lms-artist" or "lms-album" or "lms-genre" or "lms-playlist" or "lms-favorite")&&
                        current.Rows.Any(item=>item.Type=="lms-player"))
                    {
                        string targetInput=row.Parent?.StartsWith("player/library/",StringComparison.Ordinal)==true?"lms-player":"";
                        Add("add",I18n.Get("Add to the queue", "fe6d222aa9ea"),targetInput);Add("insert",I18n.Get("Insert next", "486b2099b979"),targetInput);
                        Add("play-item",I18n.Get("Play now and replace the queue", "40f851a4541c"),targetInput);
                    }
                    break;
            }
        }
        if(actions.Items.Count>0)actions.SelectedIndex=0;
        for(int i=0;i<actions.Items.Count;i++)if(actions.Items[i] is ActionChoice entry&&entry.Id==old){actions.SelectedIndex=i;break;}
        actions.Enabled=!busy&&actions.Items.Count>0;
        download.Enabled=!busy&&current!=null&&row!=null&&(kind=="daap"&&row.Type=="track"||kind=="lms"&&PrivateMediaControl.LmsPlayable(row));
        playLocal.Enabled=download.Enabled;
        cover.Enabled=!busy&&current!=null&&row?.ArtworkCount!=0&&(kind=="daap"&&row?.Type=="track"||kind=="lms"&&row?.Type=="lms-track");
        dacpPair.Enabled=!busy&&kind=="dacp";
        ConfigureAction();RefreshTransfer();
    }
    private void ConfigureAction()
    {
        var action=actions.SelectedItem as ActionChoice;var row=Selected();
        choice.Visible=action?.Input is "stream" or "client" or "roku" or "sonos-mode" or "lms-player" or "lms-repeat" or "lms-shuffle";text.Visible=action?.Input=="text";
        amount.Visible=action?.Input=="number";enabled.Visible=action?.Input=="bool";apply.Enabled=!busy&&action!=null;
        choice.Items.Clear();
        if(action?.Input=="roku")
        {
            foreach(string key in new[]{"Home","Back","Up","Down","Left","Right","Select","Play","Rev","Fwd","Info","InstantReplay","Enter","VolumeDown","VolumeUp","VolumeMute","ChannelUp","ChannelDown","PowerOn","PowerOff","InputTuner","InputHDMI1","InputHDMI2","InputHDMI3","InputHDMI4"})
                choice.Items.Add(new ValueChoice(key,key));
        }
        else if(action?.Input is "stream" or "client")
        {
            foreach(var entry in current?.Rows.Where(item=>item.Type==action.Input)??[])
                choice.Items.Add(new ValueChoice(entry.Id,entry.Name));
        }
        else if(action?.Input=="sonos-mode")
        {
            foreach(var (id,label) in new[]{("NORMAL","Normal"),("REPEAT_ALL",I18n.Get("Repeat all", "d214704beb00")),("REPEAT_ONE",I18n.Get("Repeat the title", "ba0fb24eac42")),
                ("SHUFFLE",I18n.Get("Accidental with repetition", "625d6e072ecc")),("SHUFFLE_NOREPEAT",I18n.Get("Accidental", "4200e41dec01")),("SHUFFLE_REPEAT_ONE",I18n.Get("Randomly, Repeat Titles", "f32a7d137796"))})
                choice.Items.Add(new ValueChoice(id,label));
        }
        else if(action?.Input=="lms-player")
        {
            foreach(var item in current?.Rows.Where(item=>item.Type=="lms-player"&&item.Id!=row?.Id)??[])
                choice.Items.Add(new ValueChoice(item.Id,item.Name));
        }
        else if(action?.Input is "lms-repeat" or "lms-shuffle")
        {
            choice.Items.Add(new ValueChoice("0",I18n.Get("Off", "f0ce94502ed9")));
            choice.Items.Add(new ValueChoice("1",action.Input=="lms-repeat"?I18n.Get("Individual titles", "0137e24cd4d5"):I18n.Get("Title", "abcafc82daaf")));
            choice.Items.Add(new ValueChoice("2",action.Input=="lms-repeat"?I18n.Get("All titles", "273ac811d630"):I18n.Get("Albums", "fba5903bd200")));
        }
        if(choice.Items.Count>0)choice.SelectedIndex=0;
        if(action?.Input=="number")
        {
            amount.Minimum=Math.Min(amount.Minimum,action.Minimum);amount.Maximum=Math.Max(amount.Maximum,action.Maximum);
            amount.Value=Math.Clamp(action.Id.Contains("volume",StringComparison.Ordinal)?row?.Volume??current?.Volume??50:0,action.Minimum,action.Maximum);
            amount.Minimum=action.Minimum;amount.Maximum=action.Maximum;
        }
        if(action?.Input=="text")text.Text=row?.Name??"";
        if(action?.Input=="bool")enabled.Checked=action.Id is "mute" or "group-mute"?!(row?.Muted??false):action.Id=="speaker"?row?.State!="selected":true;
    }
    private async Task Apply()
    {
        if(current==null||actions.SelectedItem is not ActionChoice action)return;
        var row=Selected();string? target=row?.Id;
        if(current.Kind=="mpd"&&action.Id=="play"&&row?.Type!="queue")target=null;
        string? selected=action.Input=="text"?text.Text:choice.Visible?(choice.SelectedItem as ValueChoice)?.Id:null;
        int? value=amount.Visible?(int)amount.Value:(action.Input is "lms-repeat" or "lms-shuffle")&&int.TryParse(selected,out int mode)?mode:null;
        bool? active=enabled.Visible?enabled.Checked:null;
        if(!Confirm(action.Name+(row==null?"":" · "+row.Name)+(selected==null?"":" · "+selected)+(value==null?"":" · "+value)+
            (active==null?"":active.Value?(" " + I18n.Get("· One", "4d28d50654eb")):(" " + I18n.Get("· Off", "2f85817f3ff9")))+(" " + I18n.Get("Executed?", "acef24316c97"))))return;
        string? password=null;
        if(current.Kind=="soundbridge"&&action.Id=="connect-server")
        {
            using var prompt=new Form();ServicesWindow.Style(prompt,I18n.Get("Connecting Music Servers", "1622472fa54e"),new Size(460,165));
            var input=new TextBox{UseSystemPasswordChar=true,Dock=DockStyle.Top,PlaceholderText=I18n.Get("Optional library password", "8cc5ecfb0bc0"),AccessibleName=I18n.Get("SoundBridge Library Password", "78a5c1f21176")};
            var close=MainWindow.Button(I18n.Get("Cancel", "f7ff1178af20"));close.DialogResult=DialogResult.Cancel;
            var connect=MainWindow.Button(I18n.Get("Connect", "0eefbbbcecf6"),true);connect.DialogResult=DialogResult.OK;
            var label=new Label{Text=I18n.Get("Enter password only for the selected music server.", "d140234dd672"),AutoSize=true,Dock=DockStyle.Top};
            var buttons=Bar(connect,close);buttons.Dock=DockStyle.Bottom;
            prompt.Controls.AddRange([buttons,input,label]);prompt.AcceptButton=connect;prompt.CancelButton=close;
            if(await SettingsNavigator.Edit(this,prompt)!=DialogResult.OK)return;
            password=input.Text;input.Clear();
        }
        var result=await engine.ControlPrivateMedia(new(current.Profile,current.Revision,action.Id,target,selected,value,active,true,password),lifetime.Token);
        if(result.View!=null)Render(result.View);else{current=null;status.Text=result.Issue??I18n.Get("Recharge the device.", "e91de713aa2a");}
    }
    private void Download()
    {
        if(current==null||Selected() is not {} row||row.Type!="track"&&!PrivateMediaControl.LmsPlayable(row))return;
        using var dialog=new FolderBrowserDialog{SelectedPath=Environment.GetFolderPath(Environment.SpecialFolder.MyMusic)};
        if(dialog.ShowDialog(this)!=DialogResult.OK)return;
        if(!Confirm(row.Name+(" " + I18n.Get("Download to the selected folder?", "bc7de7d1d63d"))))return;
        engine.StartPrivateMediaDownload(new(current.Profile,current.Revision,row.Id,dialog.SelectedPath,1073741824,true));RefreshTransfer();
    }
    private void PlayDaap()
    {
        if(current==null||Selected() is not {} row||row.Type!="track"&&!PrivateMediaControl.LmsPlayable(row))return;
        if(!Confirm(row.Name+(" " + I18n.Get("via the chosen music library?", "b853013c5378"))))return;
        var launch=engine.ReviewPrivateMediaPlay(new(current.Profile,current.Revision,row.Id,true));
        using var player=new TheaterPlayerPreview(launch.Title,(sink,token)=>engine.PlayReviewedPrivateMedia(launch,sink,token));
        player.ShowDialog(this);
    }
    private async Task Cover()
    {
        if(current==null||Selected() is not {} row||
            !(current.Kind=="daap"&&row.Type=="track"||current.Kind=="lms"&&row.Type=="lms-track"))return;
        if(!Confirm(I18n.Get("The cover of “", "c1bfb972e94d")+row.Name+I18n.Get("“Retrieve from the selected music library?”", "43fcadb04fca")))return;
        var result=await engine.ReadPrivateMediaArtwork(new(current.Profile,current.Revision,row.Id,Confirm:true),lifetime.Token);
        if(IsDisposed||!Unlocked())return;
        using var input=new MemoryStream(result.Bytes,false);using var image=Image.FromStream(input,false,true);
        using var viewer=new ArtworkViewer(Artwork.Fit(image,4096,4096),result.Title,true);
        viewer.ShowDialog(this);
    }
    private async Task PairDacp()
    {
        var profile=Profile();if(profile.Kind!="dacp")return;
        if(!Confirm((I18n.Get("Be visible for three minutes as a DACP remote control in the selected home network and", "78eb8bfbe774") + " ")+profile.Name+(" " + I18n.Get("Coupling?", "491406cafcd3"))))return;
        var value=await engine.StartDacpPair(new(profile.Id,"MultiTunnelDL",true,3,true),lifetime.Token);
        if(value.Id==null)return;string id=value.Id;
        try
        {
            var secret=engine.DacpPairPin(new(id,true));
            if(IsDisposed)return;
            using var dialog=new Form();ServicesWindow.Style(dialog,I18n.Get("Coupling DACP", "5b2d94a2ed40"),new Size(510,250));
            var body=new FlowLayoutPanel{Dock=DockStyle.Fill,FlowDirection=FlowDirection.TopDown,Padding=new Padding(14),WrapContents=false};
            body.Controls.Add(new Label{Text=I18n.Get("In the interface of the selected music server \"", "de9c44cea282")+secret.Name+I18n.Get("Select “ and enter this PIN.", "02267f081a59"),AutoSize=true,MaximumSize=new Size(460,0)});
            var pin=new Label{Text=secret.Pin,Font=new Font(Font.FontFamily,26,FontStyle.Bold),AutoSize=true,AccessibleName=I18n.Get("Four-digit coupling PIN", "efc1f8136293")};
            var notice=new Label{Text=I18n.Get("Wait for coupling …", "865f7d634a54"),AutoSize=true,AccessibleName=I18n.Get("DACP Coupling Status", "b1cbba76889f")};
            var close=MainWindow.Button(I18n.Get("Close", "b808f6e97075"));close.DialogResult=DialogResult.Cancel;body.Controls.Add(pin);body.Controls.Add(notice);body.Controls.Add(close);
            dialog.Controls.Add(body);dialog.CancelButton=close;
            using var poll=new System.Windows.Forms.Timer{Interval=350};
            poll.Tick+=(_,_)=>{if(LocalUsers.Locked||LocalSessionGuard.Covered){pin.Text="";dialog.Close();return;}
                var state=engine.DacpPairCurrent();notice.Text=state.State=="paired"?I18n.Get("coupling is stored.", "2d4849a23cc8"):state.Issue??state.State+" · "+state.Discovery;
                if(state.State is "paired" or "failed" or "closed")pin.Text="";};
            poll.Start();dialog.ShowDialog(this);poll.Stop();
        }
        finally
        {
            await engine.StopDacpPair(new(id,true),CancellationToken.None);
            if(!IsDisposed)Profiles(profile.Id);
        }
    }
    private void Listen()
    {
        var profile=Profile();if(profile.Kind!="snapcast")return;
        var capabilities=engine.SnapcastCapabilities();
        using var dialog=new Form();ServicesWindow.Style(dialog,"Snapcast-Audioausgabe",new Size(680,460));
        var grid=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=2,RowCount=10,Padding=new Padding(10),AutoScroll=true};
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,200));grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
        void Row(int i,string label,Control field){grid.Controls.Add(new Label{Text=label,AutoSize=true,Anchor=AnchorStyles.Left},0,i);grid.Controls.Add(field,1,i);}
        NumericUpDown Number(string label,int minimum,int maximum,int value)=>new(){Minimum=minimum,Maximum=maximum,Value=value,Dock=DockStyle.Left,AccessibleName=label};
        var port=Number("Snapcast-Streamport",1,65535,1704);var duration=Number(I18n.Get("Playback time in minutes", "464113d50291"),1,120,60);
        var latency=Number(I18n.Get("Local audio latency compensation in milliseconds", "f5353c24b34a"),-1000,2000,40);
        var device=new ComboBox{Dock=DockStyle.Fill,DropDownStyle=ComboBoxStyle.DropDownList,AccessibleName=I18n.Get("Windows audio device", "e6a5b7b6d284"),
            DisplayMember=nameof(SnapcastAudioDevice.Name),DataSource=capabilities.Devices.ToArray()};
        var name=new TextBox{Dock=DockStyle.Fill,Text="MultiTunnelDL",AccessibleName=I18n.Get("Snapcast client name", "5aa191d6e0f3")};
        var user=new TextBox{Dock=DockStyle.Fill,PlaceholderText="Optional",AccessibleName=I18n.Get("Snapcast username", "c6203f75635a")};
        var password=new TextBox{Dock=DockStyle.Fill,UseSystemPasswordChar=true,PlaceholderText="Optional",AccessibleName=I18n.Get("Snapcast password", "f0bf4d180966")};
        var reconnect=new CheckBox{Text=I18n.Get("Reconnect in case of short-term failure", "e9fdea22afdf"),Checked=true,AutoSize=true};
        Row(0,I18n.Get("Client name", "f329edce883e"),name);Row(1,"Audioport",port);Row(2,I18n.Get("Minutes", "135cc4d303fb"),duration);Row(3,"Latenzausgleich (ms)",latency);
        Row(4,"Audioausgabe",device);Row(5,I18n.Get("Users", "80033f8258eb"),user);Row(6,I18n.Get("Password", "a36c101570cc"),password);Row(7,I18n.Get("Reconnection", "0f6fbb86f357"),reconnect);
        Row(8,I18n.Get("Audio formats available", "806a338758df"),new Label{Text=string.Join(", ",capabilities.Codecs.Select(codec=>codec.ToUpperInvariant())),
            AutoSize=true,AccessibleName=I18n.Get("Supported Snapcast Audio Formats", "88f7b05ad2cc")});
        var start=MainWindow.Button(I18n.Get("Starting playback", "24dcb52b9f13"),true);start.DialogResult=DialogResult.OK;
        start.Enabled=device.SelectedItem!=null;
        var close=MainWindow.Button(I18n.Get("Cancel", "f7ff1178af20"));close.DialogResult=DialogResult.Cancel;Row(9,"",Bar(start,close));
        dialog.Controls.Add(grid);dialog.AcceptButton=start;dialog.CancelButton=close;
        if(dialog.ShowDialog(this)!=DialogResult.OK||device.SelectedItem is not SnapcastAudioDevice selected)return;
        if(!Confirm((I18n.Get("Audio from the selected Snapcast server", "1f31a50316be") + " ")+profile.Peer+(" " + I18n.Get("via the local audio port", "a69feace6620") + " ")+port.Value+(" " + I18n.Get("to be reproduced?", "0933b61f7a01"))))return;
        engine.StartSnapcastListen(new(profile.Id,(int)port.Value,name.Text,(int)duration.Value,(int)latency.Value,selected.Id,
            user.TextLength>0?user.Text:null,user.TextLength>0?password.Text:null,reconnect.Checked,true,selected.Name));
        RefreshTransfer();
    }
    private void RefreshTransfer()
    {
        if(IsDisposed||!Unlocked())return;var value=engine.PrivateMediaDownloadCurrent();
        cancel.Enabled=value.State is "connecting" or "downloading";progress.Value=value.Total>0?(int)Math.Clamp(1000d*value.Bytes/value.Total.Value,0,1000):0;
        transfer.Text=value.Id==null?"":(value.Name??"")+" · "+StateName(value.State)+" · "+value.Bytes.ToString("N0")+" Bytes"+(value.Issue==null?"":" · "+value.Issue);
        var snap=engine.SnapcastListenCurrent();bool audio=snap.Id!=null&&snap.State is not ("stopped" or "failed" or "idle");
        snapListen.Enabled=!busy&&!audio&&(profiles.SelectedItem as ProfileChoice)?.Profile.Kind=="snapcast";
        snapStop.Enabled=audio;
        snapStatus.Text=snap.Id==null?"":StateName(snap.State)+(snap.Codec==null?"":" · "+snap.Codec.ToUpperInvariant()+" "+snap.Rate+" Hz")+
            (snap.AudioDevice==null?"":" · "+snap.AudioDevice)+(snap.Channels>0?" · "+snap.Channels+(" " + I18n.Get("Channels", "d459d5e6a2b8")):"")+
            (snap.RttMs==null?"":" · RTT "+snap.RttMs.Value.ToString("0.0")+" ms")+
            (snap.EstimatedTimingMs==null?"":(" " + I18n.Get("· Estimated error", "f995c9a825b6") + " ")+snap.EstimatedTimingMs.Value.ToString("0.0")+" ms")+
            (snap.OutputQueuedMs==null?"":" · Audiopuffer "+snap.OutputQueuedMs.Value.ToString("0.0")+" ms")+
            (snap.RateCorrectionPpm==0?"":" · Taktkorrektur "+(snap.RateCorrectionPpm/10000d).ToString("+0.00;-0.00")+" %")+
            (" " + I18n.Get("· rejected", "a5f781d8f237") + " ")+snap.Dropped+(" " + I18n.Get("· Resynchronized", "bab3057b1893") + " ")+snap.Resyncs+(snap.Issue==null?"":" · "+snap.Issue);
    }
    private static string StateName(string value)=>value switch
    {
        "idle"=>"Ready","connecting"=>I18n.Get("Connection …", "d763d79afe32"),"connected"=>I18n.Get("Related", "0338189c985e"),"reconnecting"=>I18n.Get("Reconnect again …", "89dcb145b6b2"),
        "synchronizing"=>"Zeitabgleich …","buffering"=>"Puffere …","play" or "playing" or "PLAYING"=>I18n.Get("Playback", "033e8fc05dca"),
        "pause" or "paused" or "PAUSED_PLAYBACK"=>"Pause","stop" or "stopped" or "STOPPED"=>I18n.Get("Stopped", "f25f044d3fbb"),"downloading"=>I18n.Get("Loading", "d0e1f091f141"),
        "group-member"=>I18n.Get("Member of a loudspeaker group", "38391ebb031a"),"TRANSITIONING"=>I18n.Get("The reproduction is being prepared …", "8cd6a3ce6b23"),"NO_MEDIA_PRESENT"=>I18n.Get("No media selected", "05f1a6ffd7fc"),
        "completed"=>"Finished","cancelled"=>"Canceled","failed"=>I18n.Get("Error", "f6cc01cb7edb"),"disconnected"=>I18n.Get("Separately", "b0caf73f4640"),_=>value
    };
}
