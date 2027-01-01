using MultiTunnelDL.Core;

internal sealed class PrivateFtpWindow:Form
{
    private sealed record ProfileChoice(PrivateFtpProfileView View)
    {public override string ToString()=>View.Name+" · "+View.Peer;}
    private sealed record AdapterChoice(LocalLinkAdapter View)
    {public override string ToString()=>View.Name+" · "+View.Address;}
    private sealed record Choice(string Id,string Label){public override string ToString()=>Label;}
    private readonly Engine engine;
    private readonly string[] items;
    private readonly WindowsDirectEndpoint? endpoint;
    private readonly PrivateMediaDiscovered? discovered;
    private readonly ComboBox profiles=new(){DropDownStyle=ComboBoxStyle.DropDownList,Width=315,AccessibleName="Private FTP-Profile"};
    private readonly TextBox path=new(){Dock=DockStyle.Fill,AccessibleName=I18n.Get("FTP folder", "b34567cc3c74")};
    private readonly TextBox destination=new(){Dock=DockStyle.Fill,ReadOnly=true,AccessibleName=I18n.Get("Download target", "d0e439b95efd")};
    private readonly ListView files=new(){Dock=DockStyle.Fill,View=View.Details,FullRowSelect=true,MultiSelect=false,AccessibleName=I18n.Get("FTP files and folders", "dd3c9b833395")};
    private readonly NumericUpDown maximum=new(){Minimum=1,Maximum=1048576,Value=1024,Width=90,AccessibleName=I18n.Get("File size limitation in MiB", "96fab30ebe58")};
    private readonly CheckBox replace=new(){Text=I18n.Get("Replace existing target file", "3908190fd62a"),AutoSize=true};
    private readonly Label status=new(){Dock=DockStyle.Fill,UseMnemonic=false,AccessibleName="FTP-Status"};
    private readonly ProgressBar progress=new(){Dock=DockStyle.Fill,Maximum=1000,AccessibleName=I18n.Get("FTP transmission progress", "05bca544f519")};
    private readonly Button browse=MainWindow.Button(I18n.Get("Open the folder …", "e7e5edd9da41"),true),up=MainWindow.Button(I18n.Get("Superior", "ad31bbccb6e3")),
        download=MainWindow.Button(I18n.Get("Download …", "76937330d357"),true),upload=MainWindow.Button(I18n.Get("Upload file …", "c97e806445f2")),
        uploadJob=MainWindow.Button(I18n.Get("Release the download …", "f8f41a5f19d9")),stop=MainWindow.Button(I18n.Get("Cancel", "f7ff1178af20"));
    private readonly Button downloadTree=MainWindow.Button(I18n.Get("Download the folder …", "247b25ade2f7")),uploadTree=MainWindow.Button(I18n.Get("Upload folders …", "496d89730b29"));
    private readonly CancellationTokenSource lifetime=new();
    private readonly System.Windows.Forms.Timer timer=new(){Interval=350};
    private bool busy;
    private string? directoryMode;

    internal PrivateFtpWindow(Engine engine,IEnumerable<string>? items=null,WindowsDirectEndpoint? endpoint=null,PrivateMediaDiscovered? discovered=null)
    {
        this.engine=engine;this.items=(items??[]).ToArray();this.endpoint=endpoint;this.discovered=discovered;
        ServicesWindow.Style(this,"Privates FTP / FTPS",new Size(1000,660));MinimumSize=new Size(670,455);
        var root=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=1,RowCount=4,Padding=new Padding(10)};
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));root.RowStyles.Add(new RowStyle(SizeType.Percent,100));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));root.RowStyles.Add(new RowStyle(SizeType.AutoSize));Controls.Add(root);
        var setup=Grid(3);
        Row(setup,0,"Server",Bar(profiles,Button(I18n.Get("Add …", "cb286ffb32e4"),()=>Edit(false)),Button(I18n.Get("Edit …", "92b34c61f484"),()=>Edit(true)),Button(I18n.Get("Remove …", "ffcb437988b3"),Forget),
            Button(I18n.Get("Own release …", "b266b99f3e3e"),()=>{using var window=new FtpShareWindow(engine,this.items,endpoint);window.ShowDialog(this);})));
        Row(setup,1,I18n.Get("Folder", "33029ba1208b"),WithButtons(path,browse,up));
        Row(setup,2,I18n.Get("Download target", "d0e439b95efd"),WithButtons(destination,Button(I18n.Get("Folder …", "779b440cbf2e"),ChooseDirectory)));
        root.Controls.Add(setup,0,0);
        files.Columns.Add("Name",350);files.Columns.Add(I18n.Get("Type", "1b024183cb33"),110);files.Columns.Add(I18n.Get("Size", "aedc3f80989a"),125);files.Columns.Add(I18n.Get("Amended (UTC)", "ea6c3805cd87"),200);
        root.Controls.Add(files,0,1);
        root.Controls.Add(Bar(download,Button("Dateipfad …",ManualDownload),upload,uploadJob,downloadTree,uploadTree,stop,replace,
            new Label{Text="Limit (MiB)",AutoSize=true},maximum,Button(I18n.Get("History …", "5fb2f7b7bbf3"),History)),0,2);
        var bottom=Grid(2);Row(bottom,0,I18n.Get("Progress", "abfc3f29bb60"),progress);Row(bottom,1,"Status",status);status.Height=48;root.Controls.Add(bottom,0,3);
        destination.Text=Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        profiles.SelectedIndexChanged+=(_,_)=>{files.Items.Clear();path.Text=(profiles.SelectedItem as ProfileChoice)?.View.Root??"/";directoryMode=null;RefreshView();};
        browse.Click+=async(_,_)=>await Run(Browse);up.Click+=async(_,_)=>await Run(async()=>
        {
            var profile=Profile();string current=Ftp.PrivatePath(path.Text);
            if(current!=profile.Root)
            {
                int split=current.LastIndexOf('/');path.Text=split==0?"/":current[..split];await Browse();
            }
        });
        files.DoubleClick+=async(_,_)=>await Run(async()=>
        {
            if(Selected() is {} entry){if(entry.Directory){path.Text=entry.Path;await Browse();}else Download(entry);}
        });
        files.SelectedIndexChanged+=(_,_)=>RefreshView();
        download.Click+=(_,_)=>Safe(()=>{if(Selected() is {} entry)Download(entry);});
        upload.Click+=(_,_)=>Safe(UploadFile);uploadJob.Click+=(_,_)=>Safe(UploadJob);
        downloadTree.Click+=async(_,_)=>await Run(()=>TransferTree(false));uploadTree.Click+=async(_,_)=>await Run(()=>TransferTree(true));
        stop.Click+=(_,_)=>Safe(()=>
        {
            var view=engine.PrivateFtpCurrent();if(view.Id!=null&&Confirm(I18n.Get("Cancel this FTP file transfer?", "890ad854359d")))engine.StopPrivateFtp(new(view.Id,true));
        });
        LoadProfiles();timer.Tick+=(_,_)=>RefreshView();timer.Start();RefreshView();
        if(discovered!=null||endpoint!=null)Shown+=(_,_)=>Safe(()=>Edit(false));
        FormClosed+=(_,_)=>{timer.Stop();timer.Dispose();lifetime.Cancel();lifetime.Dispose();};
    }
    private static TableLayoutPanel Grid(int rows)
    {
        var grid=new TableLayoutPanel{Dock=DockStyle.Fill,AutoSize=true,ColumnCount=2,RowCount=rows};
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,150));grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));return grid;
    }
    private static void Row(TableLayoutPanel grid,int row,string label,Control control)
    {grid.Controls.Add(new Label{Text=label,AutoSize=true,Anchor=AnchorStyles.Left},0,row);grid.Controls.Add(control,1,row);}
    private static FlowLayoutPanel Bar(params Control[] controls)
    {var bar=new FlowLayoutPanel{Dock=DockStyle.Fill,AutoSize=true,WrapContents=true};bar.Controls.AddRange(controls);return bar;}
    private static TableLayoutPanel WithButtons(Control control,params Button[] buttons)
    {
        var grid=new TableLayoutPanel{Dock=DockStyle.Fill,AutoSize=true,ColumnCount=buttons.Length+1};
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));grid.Controls.Add(control,0,0);
        for(int i=0;i<buttons.Length;i++){grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));grid.Controls.Add(buttons[i],i+1,0);}return grid;
    }
    private Button Button(string title,Action action)
    {var button=MainWindow.Button(title);button.Click+=(_,_)=>Safe(action);return button;}
    private bool Unlocked()=>!LocalUsers.Locked&&!LocalSessionGuard.Covered;
    private bool Confirm(string message)=>Unlocked()&&MessageBox.Show(this,message,"FTP / FTPS",MessageBoxButtons.YesNo,
        MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)==DialogResult.Yes;
    private void Safe(Action action)
    {
        if(busy||!Unlocked())return;
        try{action();}catch(Exception error)when(error is not OutOfMemoryException){MessageBox.Show(this,I18n.Display(error.Message),"FTP / FTPS");}
        RefreshView();
    }
    private async Task Run(Func<Task> action)
    {
        if(busy||!Unlocked())return;busy=true;RefreshView();
        try{await action();}catch(OperationCanceledException){}
        catch(Exception error)when(error is not OutOfMemoryException){if(!IsDisposed)MessageBox.Show(this,I18n.Display(error.Message),"FTP / FTPS");}
        finally{busy=false;if(!IsDisposed)RefreshView();}
    }
    private PrivateFtpProfileView Profile()=>((ProfileChoice?)profiles.SelectedItem)?.View??throw new FormatException(I18n.Get("Select an FTP profile.", "2fb5c469defe"));
    private PrivateFtpEntry? Selected()=>files.SelectedItems.Count==1?files.SelectedItems[0].Tag as PrivateFtpEntry:null;
    private long Limit=>(long)maximum.Value*1048576;
    private void LoadProfiles(string? id=null)
    {
        id??=(profiles.SelectedItem as ProfileChoice)?.View.Id;profiles.Items.Clear();
        foreach(var item in engine.PrivateFtpProfiles())profiles.Items.Add(new ProfileChoice(item));
        if(profiles.Items.Count>0)profiles.SelectedIndex=0;
        for(int i=0;i<profiles.Items.Count;i++)if(profiles.Items[i] is ProfileChoice choice&&choice.View.Id==id){profiles.SelectedIndex=i;break;}
    }
    private void Edit(bool editing)
    {
        var previous=editing?Profile():null;
        using var dialog=new Form();ServicesWindow.Style(dialog,I18n.Get("Setting up FTP server", "a3776580f0fc"),new Size(825,550));
        var grid=Grid(10);grid.Padding=new Padding(10);grid.AutoScroll=true;dialog.Controls.Add(grid);
        var name=new TextBox{Dock=DockStyle.Fill,Text=previous?.Name??discovered?.Name??"",AccessibleName=I18n.Get("Profile name", "3f5b0786ba85")};
        var adapters=new ComboBox{Dock=DockStyle.Fill,DropDownStyle=ComboBoxStyle.DropDownList,AccessibleName=I18n.Get("Private network adapter", "7aab1a096569")};
        foreach(var adapter in Engine.DeviceLinkAdapters())adapters.Items.Add(new AdapterChoice(adapter));
        if(adapters.Items.Count>0)adapters.SelectedIndex=0;
        string? selectedAdapter=previous?.Adapter??endpoint?.Adapter,selectedId=previous?.AdapterId??endpoint?.AdapterId;
        for(int i=0;i<adapters.Items.Count;i++)if(adapters.Items[i] is AdapterChoice choice&&choice.View.Id==selectedId&&choice.View.Address==selectedAdapter)
        {adapters.SelectedIndex=i;break;}
        var peer=new TextBox{Width=230,Text=previous?.Peer??endpoint?.Peer??"",AccessibleName="FTP-Server-IP"};
        var modes=new ComboBox{Width=170,DropDownStyle=ComboBoxStyle.DropDownList,AccessibleName=I18n.Get("FTP encryption", "a097bb93fbfc")};
        modes.Items.AddRange([new Choice("explicit",I18n.Get("FTPS explicitly", "45ef65b737b6")),new Choice("implicit",I18n.Get("FTPS implicit", "931940354df9")),new Choice("plain","FTP")]);
        string initial=previous?.Mode??(discovered?.Mode=="implicit"||discovered?.Service=="_ftps._tcp.local"?"implicit":
            discovered?.Mode=="plain"?"plain":"explicit");
        modes.SelectedIndex=initial=="implicit"?1:initial=="plain"?2:0;
        var port=new NumericUpDown{Minimum=1,Maximum=65535,Width=75,Value=previous?.Port??discovered?.Port??(initial=="implicit"?990:21),AccessibleName="FTP-Port"};
        var root=new TextBox{Dock=DockStyle.Fill,Text=previous?.Root??discovered?.Path??"/",AccessibleName=I18n.Get("FTP parent folder", "9d9c6dfa5a0c")};
        var user=new TextBox{Dock=DockStyle.Fill,Text=previous?.User??"anonymous",AccessibleName=I18n.Get("FTP username", "bc1ad55da6c9")};
        var password=new TextBox{Dock=DockStyle.Fill,UseSystemPasswordChar=true,PlaceholderText=previous?.HasPassword==true?I18n.Get("Stored password", "9482e26dc8d5"):I18n.Get("Optional for Anonymous", "dcb4130e56d9"),
            AccessibleName=I18n.Get("FTP password", "65bf1b0d5d5e")};
        var tlsName=new TextBox{Dock=DockStyle.Fill,Text=previous?.TlsName??"",PlaceholderText=I18n.Get("Optional certificate name, otherwise device IP", "2413db50e40e"),AccessibleName="TLS-Servername"};
        var pin=new TextBox{Dock=DockStyle.Fill,Text=previous?.CertificatePin??"",MaxLength=64,PlaceholderText=I18n.Get("Optional SHA-256 fingerprint", "360bfb740925"),
            AccessibleName="FTPS-Zertifikatfingerabdruck"};
        var data=new ComboBox{Width=225,DropDownStyle=ComboBoxStyle.DropDownList,AccessibleName="Datenverbindungsmodus"};
        data.Items.AddRange([new Choice("passive",I18n.Get("Passive (EPSV/PASV)", "d4dd995a75e2")),new Choice("active",I18n.Get("Active (EPRT/PORT)", "bbbc00bf3860")),new Choice("auto",I18n.Get("Passive, active when rejected", "ed3c8eaa58f9"))]);
        data.SelectedIndex=previous?.DataMode=="active"?1:previous?.DataMode=="auto"?2:0;
        var atomic=new CheckBox{Text=I18n.Get("Upload with temporary filename and rename", "eed115940ae3"),Checked=previous?.AtomicUpload??true,AutoSize=true};
        var plain=new CheckBox{Text=I18n.Get("Explicitly allow unencrypted FTP", "2ee88e204f6b"),AutoSize=true,Checked=previous?.Mode=="plain"};
        Button probe=MainWindow.Button(I18n.Get("Checking certificate …", "ad068e1e3b63")),save=MainWindow.Button(I18n.Get("Save", "f6b2ff39f540"),true),cancel=MainWindow.Button(I18n.Get("Cancel", "f7ff1178af20"));
        Row(grid,0,"Name",name);Row(grid,1,"Adapter",adapters);Row(grid,2,I18n.Get("Peer", "6d1e0765218a"),Bar(peer,port,modes));
        Row(grid,3,I18n.Get("Parent folder", "af296461a45b"),root);Row(grid,4,I18n.Get("Username", "fc309e30dbbe"),user);Row(grid,5,I18n.Get("Password", "a36c101570cc"),password);
        Row(grid,6,"TLS-Name",tlsName);Row(grid,7,I18n.Get("Certificate", "3f52607cd402"),WithButtons(pin,probe));Row(grid,8,I18n.Get("Data link", "a920107a180b"),Bar(data,atomic,plain));
        Row(grid,9,"",Bar(save,cancel));cancel.DialogResult=DialogResult.Cancel;dialog.CancelButton=cancel;
        void Mode()
        {
            bool encrypted=((Choice)modes.SelectedItem!).Id!="plain";
            pin.Enabled=tlsName.Enabled=probe.Enabled=encrypted;plain.Enabled=!encrypted;
            if(encrypted)plain.Checked=false;
        }
        modes.SelectedIndexChanged+=(_,_)=>Mode();Mode();
        probe.Click+=async(_,_)=> 
        {
            if(!Unlocked()||adapters.SelectedItem is not AdapterChoice choice)return;
            string mode=((Choice)modes.SelectedItem!).Id,server=peer.Text,host=tlsName.Text;int number=(int)port.Value;
            if(!Confirm((I18n.Get("Certificate of", "6b3490de7e77") + " ")+server+":"+number+(" " + I18n.Get("Over", "b51c85417044") + " ")+choice.View.Name+(" " + I18n.Get("Showing?", "143029bfe2e6"))))return;
            probe.Enabled=save.Enabled=false;
            using var owner=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
            FormClosedEventHandler closing=(_,_)=>owner.Cancel();dialog.FormClosed+=closing;
            try
            {
                var info=await engine.ProbePrivateFtp(new(choice.View.Address,server,number,mode,choice.View.Id,host,true),owner.Token);
                if(dialog.IsDisposed||peer.Text!=server||port.Value!=number||((Choice)modes.SelectedItem!).Id!=mode||tlsName.Text!=host||
                    adapters.SelectedItem is not AdapterChoice current||current.View.Id!=choice.View.Id||current.View.Address!=choice.View.Address)return;
                string question=info.Subject+"\nSHA-256: "+info.Sha256+"\nValid until: "+info.NotAfter.ToLocalTime().ToString("g")+
                    (info.NameMatches?"":("\n" + I18n.Get("The certificate name does not match. Enter appropriate TLS names.", "dbe89a1415e5")));
                if(info.NameMatches&&info.NotBefore<=DateTime.UtcNow&&info.NotAfter>=DateTime.UtcNow&&
                    Confirm(question+("\n" + I18n.Get("Compare and adopt fingerprint with the opposite office?", "ee12162217fa"))))pin.Text=info.Sha256;
                else if(!info.NameMatches||info.NotAfter<DateTime.UtcNow||info.NotBefore>DateTime.UtcNow)
                    MessageBox.Show(dialog,question,I18n.Get("FTPS certificate", "839d9e1c100a"));
            }
            catch(OperationCanceledException){}
            catch(Exception error)when(error is not OutOfMemoryException){if(!dialog.IsDisposed)MessageBox.Show(dialog,error.Message,I18n.Get("FTPS certificate", "839d9e1c100a"));}
            finally{dialog.FormClosed-=closing;if(!dialog.IsDisposed){save.Enabled=true;Mode();}}
        };
        save.Click+=(_,_)=> 
        {
            try
            {
                if(adapters.SelectedItem is not AdapterChoice choice)throw new FormatException(I18n.Get("Select a private adapter.", "cd6cfe6e1ecb"));
                string mode=((Choice)modes.SelectedItem!).Id;
                if(!Confirm((I18n.Get("FTP profile for:", "37141c25f1f5") + " ")+peer.Text+":"+port.Value+(" " + I18n.Get("Over", "b51c85417044") + " ")+choice.View.Name+(" " + I18n.Get("Store?", "5a7505990d85"))+
                    (mode=="plain"?("\n" + I18n.Get("User name, password and data are transmitted unencrypted.", "4a6def129df6")):"")))return;
                var saved=engine.SavePrivateFtpProfile(new(name.Text,choice.View.Address,peer.Text,user.Text,password.TextLength==0?null:password.Text,
                    root.Text,(int)port.Value,mode,((Choice)data.SelectedItem!).Id,pin.Text,tlsName.Text,choice.View.Id,previous?.Id,true,plain.Checked,atomic.Checked));
                password.Clear();dialog.DialogResult=DialogResult.OK;LoadProfiles(saved.Id);
            }
            catch(Exception error)when(error is not OutOfMemoryException){MessageBox.Show(dialog,error.Message,I18n.Get("FTP profile", "e41cedcc4a0b"));}
        };
        dialog.ShowDialog(this);password.Clear();
    }
    private void Forget()
    {var profile=Profile();if(Confirm((I18n.Get("FTP profile", "e41cedcc4a0b") + " ")+profile.Name+(" " + I18n.Get("Remove?", "abca84ec5316")))){engine.ForgetPrivateFtpProfile(new(profile.Id,true));LoadProfiles();}}
    private void ChooseDirectory()
    {using var picker=new FolderBrowserDialog{SelectedPath=destination.Text};if(picker.ShowDialog(this)==DialogResult.OK)destination.Text=picker.SelectedPath;}
    private async Task Browse()
    {
        var profile=Profile();string resource=Ftp.PrivatePath(path.Text);
        if(!Confirm((I18n.Get("Folder", "33029ba1208b") + " ")+resource+" auf "+profile.Name+(" " + I18n.Get("Opening?", "c9e832413e9d"))))return;
        var listing=await engine.ListPrivateFtp(new(profile.Id,resource,true),lifetime.Token);
        if(IsDisposed)return;files.Items.Clear();path.Text=listing.Path;directoryMode=listing.DataMode;
        foreach(var entry in listing.Entries)files.Items.Add(new ListViewItem([entry.Name,entry.Directory?I18n.Get("Folder", "33029ba1208b"):I18n.Get("File", "e9028a569297"),
            entry.Bytes?.ToString("N0")??"",entry.Modified??""]){Tag=entry});
    }
    private void Download(PrivateFtpEntry entry)
    {
        if(entry.Directory)return;
        StartTransfer(new(Profile().Id,entry.Path,destination.Text,Bytes:entry.Bytes,Modified:entry.Modified,MaximumBytes:Limit));
    }
    private void ManualDownload()
    {
        var profile=Profile();
        if(DeviceSharingWindow.AskText(this,I18n.Get("Absolute FTP file path", "ce498f34b567")) is {} target)
            StartTransfer(new(profile.Id,target.Trim(),destination.Text,MaximumBytes:Limit));
    }
    private void UploadFile()
    {
        using var choose=new OpenFileDialog();if(choose.ShowDialog(this)!=DialogResult.OK)return;
        UploadSelection(choose.FileName,null,Path.GetFileName(choose.FileName));
    }
    private void UploadJob()
    {
        var jobs=engine.Snapshot().Jobs.Where(item=>item.Status=="Finished"&&item.File!=null&&File.Exists(item.File)).ToArray();
        using var choose=new Form();ServicesWindow.Style(choose,I18n.Get("Select the finished download", "a62f09fa2ad6"),new Size(680,420));
        var list=new ListView{Dock=DockStyle.Fill,View=View.Details,FullRowSelect=true,MultiSelect=false,AccessibleName=I18n.Get("Ready downloads", "acd8b0003f39")};
        list.Columns.Add(I18n.Get("File", "e9028a569297"),410);list.Columns.Add(I18n.Get("Size", "aedc3f80989a"),150);
        foreach(var item in jobs.OrderByDescending(item=>items.Contains(item.Id)))
            list.Items.Add(new ListViewItem([Path.GetFileName(item.File),item.Bytes.ToString("N0")]){Tag=item});
        var ok=MainWindow.Button(I18n.Get("Select", "0bf1eddb22bf"),true);ok.Dock=DockStyle.Bottom;
        ok.Click+=(_,_)=>{if(list.SelectedItems.Count==1)choose.DialogResult=DialogResult.OK;};
        list.DoubleClick+=(_,_)=>{if(list.SelectedItems.Count==1)choose.DialogResult=DialogResult.OK;};
        choose.Controls.Add(list);choose.Controls.Add(ok);choose.AcceptButton=ok;
        if(choose.ShowDialog(this)==DialogResult.OK&&list.SelectedItems.Count==1&&list.SelectedItems[0].Tag is DownloadItem job)
            UploadSelection(null,job.Id,Path.GetFileName(job.File));
    }
    private void UploadSelection(string? local,string? item,string proposed)
    {
        using var dialog=new Form();ServicesWindow.Style(dialog,I18n.Get("FTP upload target", "7bfc8d1a6de7"),new Size(650,175));
        var text=new TextBox{Dock=DockStyle.Top,Text=Ftp.PrivatePath(path.Text).TrimEnd('/')+"/"+proposed,AccessibleName=I18n.Get("Absolute FTP target path", "366af38a5237")};
        var accept=MainWindow.Button(I18n.Get("Next …", "66cd1676d07c"),true);accept.Dock=DockStyle.Bottom;accept.DialogResult=DialogResult.OK;
        dialog.Controls.Add(text);dialog.Controls.Add(accept);dialog.AcceptButton=accept;
        if(dialog.ShowDialog(this)==DialogResult.OK)
            StartTransfer(new(Profile().Id,text.Text.Trim(),Item:item,LocalPath:local,MaximumBytes:Limit,ReplaceExisting:replace.Checked));
    }
    private void StartTransfer(PrivateFtpRequest request)
    {
        var review=engine.PreviewPrivateFtp(request);
        string question=review.Upload?(I18n.Get("File by", "b7e1f229d786") + " ")+review.Peer+review.Path+(" " + I18n.Get("Uploading?", "50aa038a94c0")):(I18n.Get("FTP file", "1d8fad6d12c8") + " ")+review.Path+(" " + I18n.Get("Downloading?", "54489d3944f2"));
        if(review.Upload&&review.ReplaceExisting)question+=("\n" + I18n.Get("An existing target file may be replaced.", "15887b97f71f"));
        if(review.Upload&&review.AtomicUpload)question+=("\n" + I18n.Get("The counterpart must support temporary files and rename.", "32fd8d8338ff"));
        if(Confirm(question))engine.StartPrivateFtp(request with{Revision=review.Revision,Confirm=true});
    }
    private async Task TransferTree(bool sending)
    {
        var profile=Profile();string remote=Ftp.PrivatePath(sending?path.Text:Selected() is {Directory:true} selected?selected.Path:path.Text);
        string protocol=profile.Mode=="plain"?"FTP":"FTPS";
        var choice=PrivateFolderTransferDialog.Choose(this,protocol,sending,remote,remote.Split('/')[^1],destination.Text,maximum.Value);
        if(choice==null)return;
        if(sending)remote=remote.TrimEnd('/')+"/"+choice.TargetName;
        const string renameNotice="The counterpart must be able to create and rename folders. FTP does not provide a standardized conditional target check when renaming.";
        if(!Confirm((I18n.Get("Folder and file list on", "b66385ec8052") + " ")+profile.Name+(" " + I18n.Get("For the preview?", "66a31601e7aa"))+(sending?"\r\n"+renameNotice:"")))return;
        var request=new PrivateFtpTreeRequest(profile.Id,remote,choice.LocalDirectory,sending,sending?null:choice.TargetName,choice.MaximumBytes,
            choice.VerifyUpload,Confirm:true,ConfirmServerRename:sending);
        var review=await engine.PreviewPrivateFtpTree(request,lifetime.Token);
        if(PrivateFolderTransferDialog.Confirm(this,protocol,profile.Name,sending,review.LocalTarget,review.RemotePath,review.TotalBytes,review.VerifyUpload,
            review.Entries.Select(item=>(item.Name,item.Directory,item.Bytes,item.Modified??"")),sending?renameNotice:null))
            await engine.StartPrivateFtpTree(request with{Revision=review.Revision},lifetime.Token);
    }
    private void History()
    {
        using var dialog=new Form();ServicesWindow.Style(dialog,I18n.Get("Private FTP history", "e4f5c9e3a0be"),new Size(900,400));
        var list=new ListView{Dock=DockStyle.Fill,View=View.Details,FullRowSelect=true,AccessibleName=I18n.Get("FTP transmission history", "2207c298c26a")};
        list.Columns.Add(I18n.Get("Time", "74f24931f4dc"),140);list.Columns.Add(I18n.Get("File", "e9028a569297"),220);list.Columns.Add(I18n.Get("Peer", "6d1e0765218a"),145);
        list.Columns.Add(I18n.Get("Direction", "73ea47c950ba"),90);list.Columns.Add("Datenmodus",100);list.Columns.Add("Status",145);
        foreach(var item in engine.PrivateFtpHistory())list.Items.Add(new ListViewItem([item.Finished.ToLocalTime().ToString("g"),
            item.File?.Name??item.TreeTarget??"",item.Peer,item.Direction=="send"?I18n.Get("Send", "079bef4e232f"):I18n.Get("Receiving", "8e6e9ad4d24a"),item.DataMode??"",
            item.State+(item.Files!=null?" · "+item.Files.Length+(" " + I18n.Get("Files", "09cce161bf4c")):"")]){Tag=item});
        list.DoubleClick+=(_,_)=>
        {
            if(list.SelectedItems.Count==1&&list.SelectedItems[0].Tag is PrivateFtpReceipt receipt)
                PrivateFolderTransferDialog.Receipt(dialog,receipt.Mode=="plain"?"FTP":"FTPS",receipt.State,receipt.TreeTarget,receipt.Issue,receipt.Staging,
                    receipt.Files??(receipt.File==null?[]:[receipt.File]));
        };
        dialog.Controls.Add(list);dialog.ShowDialog(this);
    }
    private void RefreshView()
    {
        if(IsDisposed||!Unlocked())return;
        try
        {
            var value=engine.PrivateFtpCurrent();bool active=value.State is "connecting" or "preparing" or "receiving" or "sending" or "verifying" or "publishing";
            bool available=profiles.SelectedItem!=null&&!busy&&!active;
            browse.Enabled=up.Enabled=upload.Enabled=uploadJob.Enabled=replace.Enabled=available;
            downloadTree.Enabled=uploadTree.Enabled=available;
            download.Enabled=available&&Selected() is {Directory:false};
            stop.Enabled=active&&!busy;profiles.Enabled=!busy&&!active;
            progress.Value=value.Total is >0?(int)Math.Clamp(value.Bytes*1000d/value.Total.Value,0,1000):value.State is "received" or "sent"?1000:0;
            string label=value.State switch{"connecting"=>I18n.Get("Connection is established", "fb36fcdfb2e0"),"receiving"=>I18n.Get("Receiving", "8e6e9ad4d24a"),"sending"=>I18n.Get("Send", "079bef4e232f"),"received"=>I18n.Get("Saved", "5e2338e21142"),
                "saved-unindexed"=>I18n.Get("File stored", "45617926b4e4"),"sent-unconfirmed" or "sent"=>I18n.Get("Transferred upload", "a2dfbb33afb3"),"preparing"=>I18n.Get("Prepare the folder", "6a7f84979201"),
                "verifying"=>I18n.Get("Checking files", "e46402077c6f"),"publishing"=>I18n.Get("Publishing of packages", "806eb61f4184"),"partial"=>I18n.Get("Intermediate folders are available", "3dbf652751f0"),
                "publication-unknown" or "staging-unknown"=>I18n.Get("Counterparty status unclear", "fc53add0982f"),"cancelled"=>"Canceled","failed"=>"Failed",_=>"Ready"};
            string? mode=value.DataMode??directoryMode;
            status.Text=label+(value.Name!=null?" · "+value.Name:"")+(mode!=null?" · "+(mode=="active"?I18n.Get("Active", "8163454f378f"):mode=="passive"?I18n.Get("Passive", "3f38dff84649"):mode):"")+
                (value.Tree?" · "+value.FilesCompleted+"/"+value.TotalFiles+(" " + I18n.Get("Files", "09cce161bf4c")):"")+
                (value.CurrentFile!=null?" · "+value.CurrentFile:"")+(value.Staging!=null&&!active?(" " + I18n.Get("· Intermediate folder:", "a9be112c96c6") + " ")+value.Staging:"")+
                (value.Issue!=null?" · "+value.Issue:"");
        }
        catch(Exception error)when(error is not OutOfMemoryException){status.Text=I18n.Display(error.Message);}
    }
}
