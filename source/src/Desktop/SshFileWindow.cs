using MultiTunnelDL.Core;

internal sealed class SshFileWindow:Form
{
    private sealed record AdapterChoice(LocalLinkAdapter Adapter)
    {public override string ToString()=>Adapter.Name+" · "+Adapter.Address;}
    private sealed record ProfileChoice(SshFileProfileView Profile)
    {public override string ToString()=>Profile.Name+" · "+(Profile.Scp?"SCP":"SFTP")+" · "+Profile.Peer;}
    private readonly Engine engine;
    private readonly string[] items;
    private readonly WindowsDirectEndpoint? endpoint;
    private readonly PrivateMediaDiscovered? discovered;
    private readonly ComboBox profiles=new(){DropDownStyle=ComboBoxStyle.DropDownList,Width=350,AccessibleName="SFTP-/SCP-Profile"};
    private readonly TextBox path=new(){Dock=DockStyle.Fill,AccessibleName=I18n.Get("SSH folder", "52edffbdc949")};
    private readonly TextBox directory=new(){Dock=DockStyle.Fill,ReadOnly=true,AccessibleName=I18n.Get("Download target", "d0e439b95efd")};
    private readonly ListView entries=new(){Dock=DockStyle.Fill,View=View.Details,FullRowSelect=true,MultiSelect=false,AccessibleName=I18n.Get("SFTP files and folders", "4de26df0537b")};
    private readonly NumericUpDown maximum=new(){Minimum=1,Maximum=1048576,Value=1024,Width=100,AccessibleName=I18n.Get("File size limit in MiB", "31dc80f4e094")};
    private readonly Label connection=new(){Dock=DockStyle.Fill,UseMnemonic=false,AccessibleName=I18n.Get("SSH connection status", "951942baa6b0")};
    private readonly Label status=new(){Dock=DockStyle.Fill,UseMnemonic=false,AccessibleName=I18n.Get("SSH file transfer", "34098fb56ca3")};
    private readonly ProgressBar progress=new(){Dock=DockStyle.Fill,Maximum=1000,AccessibleName=I18n.Get("File transfer progress", "966d5c2698c6")};
    private readonly Button list=MainWindow.Button(I18n.Get("Open the folder …", "e7e5edd9da41"),true),up=MainWindow.Button(I18n.Get("Superior", "ad31bbccb6e3")),
        download=MainWindow.Button(I18n.Get("Download …", "76937330d357"),true),manual=MainWindow.Button("Dateipfad …"),upload=MainWindow.Button(I18n.Get("Upload file …", "c97e806445f2")),
        uploadJob=MainWindow.Button(I18n.Get("Release the download …", "f8f41a5f19d9")),stop=MainWindow.Button(I18n.Get("Cancel", "f7ff1178af20"));
    private readonly Button downloadTree=MainWindow.Button(I18n.Get("Download the folder …", "247b25ade2f7")),uploadTree=MainWindow.Button(I18n.Get("Upload folders …", "496d89730b29"));
    private readonly CancellationTokenSource lifetime=new();
    private readonly System.Windows.Forms.Timer timer=new(){Interval=350};
    private bool busy;
    internal SshFileWindow(Engine engine,IEnumerable<string>? selected=null,WindowsDirectEndpoint? endpoint=null,PrivateMediaDiscovered? discovered=null)
    {
        this.engine=engine;items=(selected??[]).ToArray();this.endpoint=endpoint;this.discovered=discovered;
        ServicesWindow.Style(this,I18n.Get("SFTP and SCP", "e4f313354997"),new Size(960,670));MinimumSize=new Size(640,480);FormBorderStyle=FormBorderStyle.Sizable;
        var root=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=1,RowCount=4,Padding=new Padding(10)};
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));root.RowStyles.Add(new RowStyle(SizeType.Percent,100));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));root.RowStyles.Add(new RowStyle(SizeType.AutoSize));Controls.Add(root);
        var setup=Grid(4);Row(setup,0,"Server",Bar(profiles,Button(I18n.Get("Add …", "cb286ffb32e4"),()=>Edit(false)),Button(I18n.Get("Edit …", "92b34c61f484"),()=>Edit(true)),
            Button(I18n.Get("Remove …", "ffcb437988b3"),Forget),Button(I18n.Get("Own release …", "b266b99f3e3e"),()=>{using var window=new SshShareWindow(engine,items,endpoint);window.ShowDialog(this);})));
        Row(setup,1,I18n.Get("Folder", "33029ba1208b"),WithButtons(path,list,up));Row(setup,2,I18n.Get("Download target", "d0e439b95efd"),WithButtons(directory,Button(I18n.Get("Folder …", "779b440cbf2e"),ChooseDirectory)));
        Row(setup,3,I18n.Get("Connection", "036781f17340"),connection);connection.Height=29;root.Controls.Add(setup,0,0);
        entries.Columns.Add("Name",350);entries.Columns.Add(I18n.Get("Type", "1b024183cb33"),90);entries.Columns.Add("Bytes",130);entries.Columns.Add(I18n.Get("Amended", "d63c93a908a9"),180);
        root.Controls.Add(entries,0,1);root.Controls.Add(Bar(download,manual,upload,uploadJob,downloadTree,uploadTree,stop,new Label{Text="Limit (MiB)",AutoSize=true},maximum,
            Button(I18n.Get("History …", "5fb2f7b7bbf3"),History)),0,2);
        var bottom=Grid(2);Row(bottom,0,I18n.Get("Progress", "abfc3f29bb60"),progress);Row(bottom,1,"Status",status);status.Height=42;root.Controls.Add(bottom,0,3);
        directory.Text=Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        profiles.SelectedIndexChanged+=(_,_)=>{entries.Items.Clear();path.Text=(profiles.SelectedItem as ProfileChoice)?.Profile.Root??"/";connection.Text=I18n.Get("Ready", "8d4d4830b4da");RefreshView();};
        list.Click+=async(_,_)=>await Run(List);
        up.Click+=async(_,_)=>await Run(async()=>
        {
            var profile=SelectedProfile();string current=SshFileClient.PathName(path.Text);
            if(current!=profile.Root){path.Text=SshFileClient.Parent(current);await List();}
        });
        entries.DoubleClick+=async(_,_)=>await Run(async()=>
        {if(SelectedEntry() is {} entry){if(entry.Directory){path.Text=entry.Path;await List();}else Download(entry);}});
        entries.SelectedIndexChanged+=(_,_)=>RefreshView();
        download.Click+=(_,_)=>Safe(()=>{if(SelectedEntry() is {} entry)Download(entry);});
        manual.Click+=(_,_)=>Safe(ManualDownload);upload.Click+=(_,_)=>Safe(Upload);uploadJob.Click+=(_,_)=>Safe(UploadJob);
        downloadTree.Click+=async(_,_)=>await Run(()=>TransferTree(false));uploadTree.Click+=async(_,_)=>await Run(()=>TransferTree(true));
        stop.Click+=(_,_)=>Safe(()=>{var view=engine.SshFileCurrent();if(view.Id!=null&&Confirm(I18n.Get("End file transfer?", "3135c25665f7")))engine.StopSshFile(new(view.Id,true));});
        Profiles();timer.Tick+=(_,_)=>RefreshView();timer.Start();RefreshView();
        if(discovered!=null)Shown+=(_,_)=>Safe(()=>Edit(false));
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
        MessageBox.Show(this,question,"SFTP and SCP",MessageBoxButtons.YesNo,MessageBoxIcon.Question)==DialogResult.Yes;
    private void Safe(Action action)
    {
        if(LocalUsers.Locked||LocalSessionGuard.Covered)return;
        try{action();}catch(Exception error)when(error is not OutOfMemoryException){MessageBox.Show(this,I18n.Display(error.Message),I18n.Get("SFTP and SCP", "e4f313354997"));}
    }
    private async Task Run(Func<Task> action)
    {
        if(busy||LocalUsers.Locked||LocalSessionGuard.Covered)return;busy=true;RefreshView();
        try{await action();}catch(OperationCanceledException){}
        catch(Exception error)when(error is not OutOfMemoryException){if(!IsDisposed)MessageBox.Show(this,I18n.Display(error.Message),I18n.Get("SFTP and SCP", "e4f313354997"));}
        finally{busy=false;if(!IsDisposed)RefreshView();}
    }
    private void Profiles(string? selected=null)
    {
        selected??=(profiles.SelectedItem as ProfileChoice)?.Profile.Id;profiles.Items.Clear();
        foreach(var profile in engine.SshFileProfiles())profiles.Items.Add(new ProfileChoice(profile));
        if(profiles.Items.Count>0)profiles.SelectedIndex=0;
        if(selected!=null)for(int i=0;i<profiles.Items.Count;i++)
            if(profiles.Items[i] is ProfileChoice current&&current.Profile.Id==selected){profiles.SelectedIndex=i;break;}
    }
    private SshFileProfileView SelectedProfile()=>(profiles.SelectedItem as ProfileChoice)?.Profile??throw new FormatException(I18n.Get("Select an SSH file profile.", "902421539d06"));
    private SshFileEntry? SelectedEntry()=>entries.SelectedItems.Count==1?entries.SelectedItems[0].Tag as SshFileEntry:null;
    private void ChooseDirectory()
    {using var dialog=new FolderBrowserDialog{SelectedPath=directory.Text};if(dialog.ShowDialog(this)==DialogResult.OK)directory.Text=dialog.SelectedPath;}
    private void Edit(bool edit)
    {
        var previous=edit?SelectedProfile():null;
        using var dialog=new Form();ServicesWindow.Style(dialog,I18n.Get("SSH file profile", "16b66aeff45e"),new Size(825,550));var grid=Grid(12);grid.Padding=new Padding(10);
        var network=new ComboBox{Dock=DockStyle.Fill,DropDownStyle=ComboBoxStyle.DropDownList,AccessibleName="SSH-Heimnetzadapter"};
        foreach(var item in Engine.DeviceLinkAdapters())network.Items.Add(new AdapterChoice(item));if(network.Items.Count>0)network.SelectedIndex=0;
        for(int i=0;i<network.Items.Count;i++)if(network.Items[i] is AdapterChoice choice&&
            (previous!=null&&choice.Adapter.Id==previous.AdapterId&&choice.Adapter.Address==previous.Adapter||
             previous==null&&endpoint!=null&&choice.Adapter.Id==endpoint.AdapterId&&choice.Adapter.Address==endpoint.Adapter))
            {network.SelectedIndex=i;break;}
        TextBox Field(string label,string? value=null)=>new(){Dock=DockStyle.Fill,AccessibleName=label,Text=value??""};
        var name=Field(I18n.Get("Profile name", "3f5b0786ba85"),previous?.Name??discovered?.Name??"SFTP");var peer=Field("SSH-Server-IP",previous?.Peer??endpoint?.Peer);
        var port=new NumericUpDown{Minimum=1,Maximum=65535,Value=previous?.Port??discovered?.Port??22,Width=100,AccessibleName="SSH-Port"};
        var root=Field(I18n.Get("Parent folder", "af296461a45b"),previous?.Root??discovered?.Path??"/");var user=Field(I18n.Get("Username", "fc309e30dbbe"),previous?.User);
        var password=Field(I18n.Get("Password", "a36c101570cc"));password.UseSystemPasswordChar=true;
        if(previous?.HasPassword==true)password.PlaceholderText=I18n.Get("Keep the stored password", "86ab14cae475");
        var key=Field(I18n.Get("Private key file", "d08457226f84"),previous?.KeyFile);key.ReadOnly=true;
        var passphrase=Field(I18n.Get("Key password", "91fe2c2a8237"));passphrase.UseSystemPasswordChar=true;
        if(previous?.HasPassphrase==true)passphrase.PlaceholderText=I18n.Get("Keep the stored key password", "fadbdf97b951");
        var fingerprint=Field(I18n.Get("Host key SHA-256", "4034d80f47e7"),previous?.Fingerprint);
        var scp=new CheckBox{Text=I18n.Get("SCP for file transfer (folder list and upload completion via SFTP)", "5425f8f5b0de"),Checked=previous?.Scp??false,AutoSize=true};
        var legacy=new CheckBox{Text=I18n.Get("Allow older SSH algorithms", "bd1b60a33f7c"),Checked=previous?.Legacy??false,AutoSize=true};
        var clear=new CheckBox{Text=I18n.Get("Remove account password", "6c7e4595fa0d"),AutoSize=true};var clearPhrase=new CheckBox{Text=I18n.Get("Remove key password", "05e15b1fafb6"),AutoSize=true};
        var probe=MainWindow.Button(I18n.Get("Retrieve the host key …", "647a7a4b1d99"));var save=MainWindow.Button(I18n.Get("Save", "f6b2ff39f540"),true);
        var chooseKey=Button(I18n.Get("File …", "9cd0d32fc9e5"),()=>
        {
            using var select=new OpenFileDialog{Title=I18n.Get("Private SSH key file", "ba5b5b1575fa")};
            if(select.ShowDialog(dialog)==DialogResult.OK){key.Text=select.FileName;passphrase.Clear();}
        });
        Row(grid,0,I18n.Get("Profile name", "3f5b0786ba85"),name);Row(grid,1,"Adapter",network);Row(grid,2,"Server-IP",peer);Row(grid,3,"Port",port);
        Row(grid,4,I18n.Get("Parent folder", "af296461a45b"),root);Row(grid,5,I18n.Get("Users", "80033f8258eb"),user);Row(grid,6,I18n.Get("Password", "a36c101570cc"),password);
        Row(grid,7,I18n.Get("Private key file", "d08457226f84"),WithButtons(key,chooseKey,Button(I18n.Get("Remove", "3828375a2d45"),()=>{key.Clear();passphrase.Clear();})));
        Row(grid,8,I18n.Get("Key password", "91fe2c2a8237"),passphrase);Row(grid,9,I18n.Get("Host key", "e861bfb5921b"),WithButtons(fingerprint,probe));Row(grid,10,I18n.Get("Protocol", "9c8cc5cff19d"),Bar(scp,legacy));
        Row(grid,11,"",Bar(save,clear,clearPhrase));dialog.Controls.Add(grid);
        LocalLinkAdapter Link()=>(network.SelectedItem as AdapterChoice)?.Adapter??throw new FormatException(I18n.Get("Select a local adapter.", "acd80439d2b0"));
        peer.TextChanged+=(_,_)=>fingerprint.Clear();port.ValueChanged+=(_,_)=>fingerprint.Clear();
        probe.Click+=async(_,_)=> 
        {
            if(!Confirm(I18n.Get("Retrieve host key of this SSH server without password or private key?", "dd61835ba881")))return;
            probe.Enabled=false;
            try
            {
                var link=Link();var result=await engine.ProbeSshFile(new(link.Address,peer.Text,(int)port.Value,legacy.Checked,link.Id,true),lifetime.Token);
                if(!dialog.IsDisposed&&MessageBox.Show(dialog,result.Algorithm+"\r\nSHA-256 "+result.Sha256+
                    ("\r\n" + I18n.Get("Does the host key match your server?", "b644d8a5ddb6")),"SSH",MessageBoxButtons.YesNo,MessageBoxIcon.Question)==DialogResult.Yes)
                    fingerprint.Text=result.Sha256;
            }
            catch(OperationCanceledException){}
            catch(Exception error)when(error is not OutOfMemoryException){if(!dialog.IsDisposed)MessageBox.Show(dialog,error.Message,"SSH");}
            finally{if(!dialog.IsDisposed)probe.Enabled=true;}
        };
        save.Click+=(_,_)=>Safe(()=>
        {
            if(!Confirm(I18n.Get("Store SSH access for this single counterpart and host key?", "880528bf400c")))return;
            var link=Link();var profile=engine.SaveSshFileProfile(new(name.Text,link.Address,peer.Text,user.Text,fingerprint.Text,root.Text,(int)port.Value,
                clear.Checked?"":password.Text.Length==0?null:password.Text,key.Text,
                clearPhrase.Checked?"":passphrase.Text.Length==0?null:passphrase.Text,legacy.Checked,scp.Checked,previous?.Id,link.Id,true));
            password.Clear();passphrase.Clear();Profiles(profile.Id);dialog.DialogResult=DialogResult.OK;
        });
        dialog.ShowDialog(this);password.Clear();passphrase.Clear();
    }
    private void Forget()
    {var profile=SelectedProfile();if(Confirm((I18n.Get("Stored SSH profile", "923dbb65e8af") + " ")+profile.Name+(" " + I18n.Get("Remove?", "abca84ec5316")))){engine.ForgetSshFileProfile(new(profile.Id,true));Profiles();}}
    private async Task List()
    {
        var profile=SelectedProfile();if(!Confirm((I18n.Get("SFTP folder", "a4b458cb21b2") + " ")+path.Text+" auf "+profile.Name+(" " + I18n.Get("Retrieve?", "2af09aad376e"))))return;
        var result=await engine.ListSshFiles(new(profile.Id,path.Text,true),lifetime.Token);
        connection.Text=result.Protocol+" · "+result.HostKeyAlgorithm;entries.Items.Clear();
        foreach(var item in result.Entries)entries.Items.Add(new ListViewItem([item.Name,item.Directory?I18n.Get("Folder", "33029ba1208b"):I18n.Get("File", "e9028a569297"),item.Directory?"":item.Bytes.ToString("N0"),
            item.Modified?.ToLocalTime().ToString("g")??""]){Tag=item});
    }
    private void Download(SshFileEntry entry)
    {
        if(entry.Directory)return;
        var profile=SelectedProfile();StartDownload(profile,new(profile.Id,entry.Path,directory.Text,Bytes:entry.Bytes,Modified:entry.Modified,
            MaximumBytes:Math.Max(1,entry.Bytes)));
    }
    private void ManualDownload()
    {
        var profile=SelectedProfile();using var dialog=new Form();ServicesWindow.Style(dialog,I18n.Get("Absolute SSH file path", "66ef1cdf1689"),new Size(650,150));
        var value=new TextBox{Dock=DockStyle.Top,Text=path.Text.TrimEnd('/')+"/",AccessibleName=I18n.Get("Absolutely remote file path", "e56d31698c85")};
        var apply=MainWindow.Button(I18n.Get("Next …", "66cd1676d07c"),true);apply.Dock=DockStyle.Bottom;apply.DialogResult=DialogResult.OK;
        dialog.Controls.AddRange([value,apply]);dialog.AcceptButton=apply;
        if(dialog.ShowDialog(this)==DialogResult.OK)StartDownload(profile,new(profile.Id,value.Text,directory.Text,MaximumBytes:(long)maximum.Value*1048576));
    }
    private void StartDownload(SshFileProfileView profile,SshFileRequest request)
    {
        var review=engine.PreviewSshFile(request);
        if(Confirm(review.Name+(" " + I18n.Get("Over", "b51c85417044") + " ")+review.Protocol+" von "+profile.Name+(" " + I18n.Get("Downloading?", "54489d3944f2"))))
            engine.StartSshFile(request with{Revision=review.Revision,Confirm=true});
    }
    private void Upload()
    {
        var profile=SelectedProfile();using var dialog=new OpenFileDialog();if(dialog.ShowDialog(this)!=DialogResult.OK)return;
        StartUpload(profile,new(profile.Id,SshFileClient.Child(path.Text,Path.GetFileName(dialog.FileName)),LocalPath:dialog.FileName,
            MaximumBytes:Math.Max(1,new FileInfo(dialog.FileName).Length)));
    }
    private void UploadJob()
    {
        var profile=SelectedProfile();
        using var dialog=new Form();ServicesWindow.Style(dialog,I18n.Get("Select the finished download", "a62f09fa2ad6"),new Size(700,435));
        var listView=new ListView{Dock=DockStyle.Fill,View=View.Details,FullRowSelect=true,MultiSelect=false,AccessibleName=I18n.Get("Ready downloads", "acd8b0003f39")};
        listView.Columns.Add(I18n.Get("File", "e9028a569297"),460);listView.Columns.Add("Bytes",140);
        foreach(var job in engine.Snapshot().Jobs.Where(item=>item.Status=="Finished"&&File.Exists(item.File)).Take(2000).OrderByDescending(item=>items.Contains(item.Id)))
            listView.Items.Add(new ListViewItem([Path.GetFileName(job.File),job.Bytes.ToString("N0")]){Tag=job.Id});
        var select=MainWindow.Button(I18n.Get("Select", "0bf1eddb22bf"),true);select.Dock=DockStyle.Bottom;select.DialogResult=DialogResult.OK;
        dialog.Controls.AddRange([listView,select]);dialog.AcceptButton=select;
        if(dialog.ShowDialog(this)!=DialogResult.OK||listView.SelectedItems.Count!=1)return;
        string id=(string)listView.SelectedItems[0].Tag!;var selected=engine.Snapshot().Jobs.First(item=>item.Id==id);
        StartUpload(profile,new(profile.Id,SshFileClient.Child(path.Text,Path.GetFileName(selected.File)),Item:id,
            MaximumBytes:Math.Max(1,new FileInfo(selected.File).Length)));
    }
    private void StartUpload(SshFileProfileView profile,SshFileRequest request)
    {
        var review=engine.PreviewSshFile(request);
        if(Confirm(review.Name+(" " + I18n.Get("Over", "b51c85417044") + " ")+review.Protocol+(" " + I18n.Get("as a new file on", "f2779faae822") + " ")+profile.Name+(" " + I18n.Get("Put it down?", "6f921fbf49ba"))))
            engine.StartSshFile(request with{Confirm=true,Revision=review.Revision});
    }
    private async Task TransferTree(bool sending)
    {
        var profile=SelectedProfile();string remote=sending?path.Text:SelectedEntry() is {Directory:true} selected?selected.Path:path.Text;
        remote=SshFileClient.PathName(remote);
        var choice=PrivateFolderTransferDialog.Choose(this,"SFTP",sending,remote,remote.Split('/')[^1],directory.Text,maximum.Value);
        if(choice==null)return;
        if(sending)remote=SshFileClient.Child(remote,choice.TargetName);
        if(!Confirm((I18n.Get("Folder and file list on", "b66385ec8052") + " ")+profile.Name+(" " + I18n.Get("Get for the SFTP preview?", "afc1cf4cb488"))))return;
        var request=new SshTreeRequest(profile.Id,remote,choice.LocalDirectory,sending,sending?null:choice.TargetName,
            choice.MaximumBytes,choice.VerifyUpload,Confirm:true);
        var review=await engine.PreviewSshTree(request,lifetime.Token);
        if(PrivateFolderTransferDialog.Confirm(this,"SFTP",profile.Name,sending,review.LocalTarget,review.RemotePath,review.TotalBytes,review.VerifyUpload,
            review.Entries.Select(entry=>(entry.Name,entry.Directory,entry.Bytes,entry.Modified?.ToLocalTime().ToString("g")??"")),
            profile.Scp?I18n.Get("Folder transfers use SFTP for file lists and secure publishing.", "8d14da2e37ea"):null))
            await engine.StartSshTree(request with{Revision=review.Revision},lifetime.Token);
    }
    private void History()
    {
        using var dialog=new Form();ServicesWindow.Style(dialog,I18n.Get("SSH file history", "4cd6e8c4fab3"),new Size(850,420));
        var list=new ListView{Dock=DockStyle.Fill,View=View.Details,FullRowSelect=true,AccessibleName=I18n.Get("SSH file history", "4cd6e8c4fab3")};
        list.Columns.Add(I18n.Get("Time", "74f24931f4dc"),140);list.Columns.Add(I18n.Get("File", "e9028a569297"),250);list.Columns.Add(I18n.Get("Peer", "6d1e0765218a"),145);list.Columns.Add(I18n.Get("Protocol", "9c8cc5cff19d"),90);list.Columns.Add("Status",150);
        foreach(var receipt in engine.SshFileHistory())list.Items.Add(new ListViewItem([receipt.Finished.ToLocalTime().ToString("g"),receipt.File?.Name??receipt.TreeTarget??"",
            receipt.Peer,receipt.Protocol,receipt.State+(receipt.Files!=null?" · "+receipt.Files.Length+(" " + I18n.Get("Files", "09cce161bf4c")):"")]){Tag=receipt});
        list.DoubleClick+=(_,_)=>
        {
            if(list.SelectedItems.Count==1&&list.SelectedItems[0].Tag is SshFileReceipt receipt)
                PrivateFolderTransferDialog.Receipt(dialog,receipt.Protocol,receipt.State,receipt.TreeTarget,receipt.Issue,receipt.Staging,
                    receipt.Files??(receipt.File==null?[]:[receipt.File]));
        };
        dialog.Controls.Add(list);dialog.ShowDialog(this);
    }
    internal static string Describe(SshFileStatus view)=>view.State switch
    {
        "connecting"=>I18n.Get("Connection …", "d763d79afe32"),"preparing"=>I18n.Get("Prepare the folder", "6a7f84979201"),"receiving"=>(I18n.Get("Received ·", "9925a756267e") + " ")+view.Name,"sending"=>(I18n.Get("Send ·", "47d2c0335843") + " ")+view.Name,
        "verifying"=>(I18n.Get("Checking ·", "46e82eab30de") + " ")+view.Name,"publishing"=>(I18n.Get("Publishing ·", "5185d7d31fe8") + " ")+view.Name,_=>view.Issue??(view.State=="idle"?"Ready":view.State)
    };
    private void RefreshView()
    {
        if(IsDisposed||LocalUsers.Locked||LocalSessionGuard.Covered)return;
        try
        {
            var view=engine.SshFileCurrent();bool active=view.State is "connecting" or "preparing" or "sending" or "receiving" or "verifying" or "publishing",selected=profiles.SelectedItem!=null;
            list.Enabled=up.Enabled=selected&&!busy;
            download.Enabled=selected&&!busy&&!active&&SelectedEntry() is {Directory:false};
            manual.Enabled=upload.Enabled=uploadJob.Enabled=selected&&!busy&&!active;stop.Enabled=active;
            downloadTree.Enabled=uploadTree.Enabled=selected&&!busy&&!active;
            status.Text=Describe(view)+(view.Tree?" · "+view.FilesCompleted+"/"+view.TotalFiles+(" " + I18n.Get("Files", "09cce161bf4c")):"")+
                (view.CurrentFile!=null?" · "+view.CurrentFile:"")+(view.Staging!=null&&!active?(" " + I18n.Get("· Intermediate folder:", "a9be112c96c6") + " ")+view.Staging:"");
            if(active&&view.Protocol!=null)connection.Text=view.Protocol+(" " + I18n.Get("· Host key bound", "129562f642bd"));
            progress.Value=view.Total>0?(int)Math.Clamp(view.Bytes*1000d/view.Total.Value,0,1000):view.State is "received" or "sent"?1000:0;
        }
        catch(Exception error)when(error is not OutOfMemoryException){status.Text=I18n.Display(error.Message);}
    }
}
