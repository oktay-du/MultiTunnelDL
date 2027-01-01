using MultiTunnelDL.Core;

internal sealed class WebDavWindow:Form
{
    private sealed record AdapterChoice(LocalLinkAdapter Adapter)
    {public override string ToString()=>Adapter.Name+" · "+Adapter.Address;}
    private sealed record ProfileChoice(WebDavProfileView Profile)
    {public override string ToString()=>Profile.Name+" · "+Profile.Peer;}
    private sealed record Selection(string Value,string Label,int Kind){public override string ToString()=>Label;}
    private readonly Engine engine;
    private readonly PrivateMediaDiscovered? discovered;
    private readonly List<string> items=[],paths=[],folders=[];
    private readonly ComboBox adapter=new(){DropDownStyle=ComboBoxStyle.DropDownList,Width=340,AccessibleName="WebDAV-Netzwerkadapter"};
    private readonly TextBox peer=new(){Width=160,PlaceholderText=I18n.Get("Device IP", "2f7a6e8e721c"),AccessibleName=I18n.Get("WebDAV counterpart", "de15b0f45c1e")};
    private readonly NumericUpDown port=new(){Minimum=0,Maximum=65535,Value=0,Width=85,AccessibleName=I18n.Get("WebDAV port (0 automatic)", "b48c13e3391d")};
    private readonly NumericUpDown minutes=new(){Minimum=1,Maximum=120,Value=15,Width=65,AccessibleName=I18n.Get("Duration in minutes", "56483823cc34")};
    private readonly NumericUpDown maximum=new(){Minimum=1,Maximum=1048576,Value=1024,Width=95,AccessibleName=I18n.Get("Maximum reception size in MiB", "a5d196c69525")};
    private readonly CheckBox receive=new(){Text=I18n.Get("Accept file offers", "735390ed9ec4"),AutoSize=true};
    private readonly CheckBox discovery=new(){Text=I18n.Get("Findable for selected counterpart", "f6b77f290d86"),AutoSize=true};
    private readonly CheckBox extendedWrites=new(){Text=I18n.Get("Extended writing range", "1bf6adaf5fda"),AutoSize=true,
        AccessibleDescription=I18n.Get("Manage files and folders in the temporary reception area, then take over finished files.", "a740be5b6522")};
    private readonly TextBox directory=new(){Dock=DockStyle.Fill,ReadOnly=true,AccessibleName=I18n.Get("WebDAV reception folder", "6c04996294d4")};
    private readonly ListBox files=new(){Dock=DockStyle.Fill,SelectionMode=SelectionMode.MultiExtended,AccessibleName=I18n.Get("Files and folders to be shared", "a9447f5df34b")};
    private readonly TextBox address=new(){Dock=DockStyle.Fill,ReadOnly=true,AccessibleName=I18n.Get("WebDAV address", "26cbef2689dc")};
    private readonly TextBox fingerprint=new(){Dock=DockStyle.Fill,ReadOnly=true,AccessibleName=I18n.Get("Certificate of Release Fingerprint", "4f57d8488db1")};
    private readonly TextBox offer=new(){Dock=DockStyle.Fill,ReadOnly=true,AccessibleName="WebDAV-Uploadangebot"};
    private readonly Label serverStatus=new(){Dock=DockStyle.Fill,UseMnemonic=false,AccessibleName=I18n.Get("WebDAV release status", "cf1ab7325641")};
    private readonly Button start=MainWindow.Button(I18n.Get("Start release …", "a388430b5225"),true),stop=MainWindow.Button(I18n.Get("Exit", "60935a92d7da")),
        access=MainWindow.Button(I18n.Get("Show access data …", "7b5fd2dd97ee")),accept=MainWindow.Button(I18n.Get("Accept upload …", "77fd6564a4c3"),true),reject=MainWindow.Button(I18n.Get("Decline", "7be75ced7162"));
    private readonly Button staged=MainWindow.Button(I18n.Get("Prepared files …", "2e67449f13bb"));
    private readonly ComboBox profiles=new(){DropDownStyle=ComboBoxStyle.DropDownList,Width=330,AccessibleName=I18n.Get("Stored WebDAV servers", "baf6f956f2b2")};
    private readonly TextBox remotePath=new(){Dock=DockStyle.Fill,AccessibleName=I18n.Get("WebDAV root folder", "cd5d7e4dac57")};
    private readonly ListView remote=new(){Dock=DockStyle.Fill,View=View.Details,FullRowSelect=true,MultiSelect=false,AccessibleName=I18n.Get("WebDAV files", "4a930e964001")};
    private readonly TextBox downloadDirectory=new(){Dock=DockStyle.Fill,ReadOnly=true,AccessibleName=I18n.Get("Destination folder for WebDAV downloads", "21432e8f3e83")};
    private readonly Label clientStatus=new(){Dock=DockStyle.Fill,UseMnemonic=false,AccessibleName=I18n.Get("WebDAV client status", "7458d20caf28")};
    private readonly ProgressBar progress=new(){Dock=DockStyle.Fill,Maximum=1000,AccessibleName=I18n.Get("WebDAV file progress", "98237d838808")};
    private readonly Button open=MainWindow.Button(I18n.Get("Open the folder …", "e7e5edd9da41"),true),up=MainWindow.Button(I18n.Get("Higher level folder", "7537a939fd71")),
        download=MainWindow.Button(I18n.Get("Download …", "76937330d357"),true),upload=MainWindow.Button(I18n.Get("Upload file …", "c97e806445f2")),abort=MainWindow.Button(I18n.Get("Cancel", "f7ff1178af20"));
    private readonly Button editRemote=MainWindow.Button("Dateioperationen …");
    private readonly Button downloadTree=MainWindow.Button(I18n.Get("Download the folder …", "247b25ade2f7")),uploadTree=MainWindow.Button(I18n.Get("Upload folders …", "496d89730b29"));
    private readonly CancellationTokenSource lifetime=new();
    private readonly System.Windows.Forms.Timer timer=new(){Interval=400};
    private bool busy;
    internal WebDavWindow(Engine engine,IEnumerable<string>? selected=null,WindowsDirectEndpoint? endpoint=null,PrivateMediaDiscovered? discovered=null)
    {
        this.engine=engine;this.discovered=discovered;items.AddRange((selected??[]).Take(32));ServicesWindow.Style(this,"WebDAV",new Size(1020,700));
        MinimumSize=new Size(650,490);FormBorderStyle=FormBorderStyle.Sizable;
        var tabs=new TabControl{Dock=DockStyle.Fill,AccessibleName=I18n.Get("WebDAV Sharing and Client", "6e3c68319fa6")};
        var serverTab=new TabPage(I18n.Get("Own release", "dfcb04f7ddaf"));var clientTab=new TabPage(I18n.Get("Remote files", "8aeaf403a437"));tabs.TabPages.AddRange([serverTab,clientTab]);Controls.Add(tabs);
        var serverGrid=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=1,RowCount=4,Padding=new Padding(10)};
        serverGrid.RowStyles.Add(new RowStyle(SizeType.AutoSize));serverGrid.RowStyles.Add(new RowStyle(SizeType.Percent,100));
        serverGrid.RowStyles.Add(new RowStyle(SizeType.AutoSize));serverGrid.RowStyles.Add(new RowStyle(SizeType.AutoSize));serverTab.Controls.Add(serverGrid);
        var setup=Grid(4);Row(setup,0,"Adapter",Bar(adapter,Button(I18n.Get("Refresh", "96bf0098166f"),Adapters)));
        Row(setup,1,I18n.Get("Peer", "6d1e0765218a"),Bar(peer,new Label{Text=I18n.Get("Port (0 automatic)", "84153c524720"),AutoSize=true},port));
        Row(setup,2,I18n.Get("Share", "3c540fe0d6fe"),Bar(minutes,new Label{Text=I18n.Get("Minutes", "135cc4d303fb"),AutoSize=true},maximum,new Label{Text="MiB",AutoSize=true},receive,discovery,extendedWrites));
        Row(setup,3,I18n.Get("Receiving folders", "9840d0dec9d2"),WithButton(directory,Button(I18n.Get("Folder …", "779b440cbf2e"),()=>ChooseDirectory(directory))));
        serverGrid.Controls.Add(setup,0,0);serverGrid.Controls.Add(files,0,1);
        serverGrid.Controls.Add(Bar(Button(I18n.Get("Files …", "694a22f7c5b8"),ChooseFiles),Button(I18n.Get("Add folders …", "7a77602d30ee"),ChooseFolder),Button(I18n.Get("Remove", "3828375a2d45"),Remove),start,stop,access,staged),0,2);
        var summary=Grid(4);Row(summary,0,I18n.Get("Address", "79e5cf20de0b"),address);Row(summary,1,"SHA-256",fingerprint);
        Row(summary,2,I18n.Get("Offer", "ca46dae1a47a"),WithButton(offer,accept,reject));Row(summary,3,"Status",serverStatus);serverStatus.Height=45;serverGrid.Controls.Add(summary,0,3);
        var clientGrid=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=1,RowCount=4,Padding=new Padding(10)};
        clientGrid.RowStyles.Add(new RowStyle(SizeType.AutoSize));clientGrid.RowStyles.Add(new RowStyle(SizeType.Percent,100));
        clientGrid.RowStyles.Add(new RowStyle(SizeType.AutoSize));clientGrid.RowStyles.Add(new RowStyle(SizeType.AutoSize));clientTab.Controls.Add(clientGrid);
        var clientSetup=Grid(3);Row(clientSetup,0,"Server",Bar(profiles,Button(I18n.Get("Add …", "cb286ffb32e4"),()=>EditProfile(false)),Button(I18n.Get("Edit …", "92b34c61f484"),()=>EditProfile(true)),
            Button(I18n.Get("Remove …", "ffcb437988b3"),ForgetProfile)));
        Row(clientSetup,1,I18n.Get("Folder", "33029ba1208b"),WithButton(remotePath,open,up));Row(clientSetup,2,I18n.Get("Download target", "d0e439b95efd"),WithButton(downloadDirectory,Button(I18n.Get("Folder …", "779b440cbf2e"),()=>ChooseDirectory(downloadDirectory))));
        clientGrid.Controls.Add(clientSetup,0,0);
        remote.Columns.Add("Name",340);remote.Columns.Add(I18n.Get("Type", "1b024183cb33"),100);remote.Columns.Add("Bytes",120);remote.Columns.Add(I18n.Get("Amended", "d63c93a908a9"),180);
        clientGrid.Controls.Add(remote,0,1);clientGrid.Controls.Add(Bar(download,upload,downloadTree,uploadTree,editRemote,abort,Button(I18n.Get("History …", "5fb2f7b7bbf3"),History)),0,2);
        var bottom=Grid(2);Row(bottom,0,I18n.Get("Progress", "abfc3f29bb60"),progress);Row(bottom,1,"Status",clientStatus);clientStatus.Height=45;clientGrid.Controls.Add(bottom,0,3);
        directory.Text=downloadDirectory.Text=Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        start.Click+=async(_,_)=>await Run(Start);
        staged.Click+=async(_,_)=>await Run(PublishStaged);
        receive.CheckedChanged+=(_,_)=>{if(!receive.Checked)extendedWrites.Checked=false;RefreshView();};
        stop.Click+=async(_,_)=>await Run(async()=>
        {var current=engine.WebDavCurrent();if(current.Id!=null&&Confirm(I18n.Get("End WebDAV release?", "4507a005936d")))await engine.StopWebDavServer(new(current.Id,true),lifetime.Token);});
        access.Click+=(_,_)=>Safe(Access);accept.Click+=(_,_)=>Approve(true);reject.Click+=(_,_)=>Approve(false);
        profiles.SelectedIndexChanged+=(_,_)=>{remote.Items.Clear();remotePath.Text=(profiles.SelectedItem as ProfileChoice)?.Profile.Root??"";RefreshView();};
        open.Click+=async(_,_)=>await Run(List);
        up.Click+=async(_,_)=>await Run(async()=>
        {
            var profile=SelectedProfile();string name=WebDavProtocol.PathName(remotePath.Text),root=WebDavProtocol.PathName(profile.Root);
            if(name!=root){remotePath.Text=WebDavProtocol.Href(WebDavProtocol.Parent(name),true);await List();}
        });
        remote.DoubleClick+=async(_,_)=>await Run(async()=>
        {if(SelectedRemote() is {} entry){if(entry.Directory){remotePath.Text=entry.Path;await List();}else Download(entry);}});
        remote.SelectedIndexChanged+=(_,_)=>RefreshView();
        download.Click+=(_,_)=>Safe(()=>{if(SelectedRemote() is {} entry)Download(entry);});
        upload.Click+=(_,_)=>Safe(Upload);abort.Click+=(_,_)=>Safe(()=>
        {var current=engine.WebDavFileCurrent();if(current.Id!=null&&Confirm(I18n.Get("End WebDAV file transfer?", "474782a1d4c6")))engine.StopWebDavFile(new(current.Id,true));});
        editRemote.Click+=async(_,_)=>await Run(EditRemote);
        downloadTree.Click+=async(_,_)=>await Run(()=>TransferTree(false));
        uploadTree.Click+=async(_,_)=>await Run(()=>TransferTree(true));
        Adapters();Profiles();RenderFiles();
        if(endpoint!=null)
        {
            for(int i=0;i<adapter.Items.Count;i++)
                if(adapter.Items[i] is AdapterChoice choice && choice.Adapter.Address==endpoint.Adapter && choice.Adapter.Id==endpoint.AdapterId)
                {adapter.SelectedIndex=i;break;}
            peer.Text=endpoint.Peer;
        }
        timer.Tick+=(_,_)=>RefreshView();timer.Start();RefreshView();
        if(discovered!=null){tabs.SelectedTab=clientTab;Shown+=(_,_)=>Safe(()=>EditProfile(false));}
        FormClosed+=(_,_)=>{timer.Stop();timer.Dispose();lifetime.Cancel();lifetime.Dispose();};
    }
    private static TableLayoutPanel Grid(int rows)
    {
        var grid=new TableLayoutPanel{Dock=DockStyle.Fill,AutoSize=true,ColumnCount=2,RowCount=rows};
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,155));grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));return grid;
    }
    private static void Row(TableLayoutPanel grid,int row,string name,Control control)
    {grid.Controls.Add(new Label{Text=name,AutoSize=true,Anchor=AnchorStyles.Left},0,row);grid.Controls.Add(control,1,row);}
    private static FlowLayoutPanel Bar(params Control[] controls)
    {var bar=new FlowLayoutPanel{Dock=DockStyle.Fill,AutoSize=true,WrapContents=true,Padding=new Padding(1)};bar.Controls.AddRange(controls);return bar;}
    private static TableLayoutPanel WithButton(Control edit,params Button[] buttons)
    {
        var grid=new TableLayoutPanel{Dock=DockStyle.Fill,AutoSize=true,ColumnCount=buttons.Length+1};
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));grid.Controls.Add(edit,0,0);
        for(int i=0;i<buttons.Length;i++){grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));grid.Controls.Add(buttons[i],i+1,0);}
        return grid;
    }
    private Button Button(string caption,Action command)
    {var button=MainWindow.Button(caption);button.Click+=(_,_)=>Safe(command);return button;}
    private bool Confirm(string question)=>!LocalUsers.Locked && !LocalSessionGuard.Covered &&
        MessageBox.Show(this,question,"WebDAV",MessageBoxButtons.YesNo,MessageBoxIcon.Question)==DialogResult.Yes;
    private void Safe(Action command)
    {
        if(LocalUsers.Locked || LocalSessionGuard.Covered)return;
        try{command();}catch(Exception error)when(error is not OutOfMemoryException){MessageBox.Show(this,I18n.Display(error.Message),"WebDAV");}
    }
    private async Task Run(Func<Task> command)
    {
        if(busy||LocalUsers.Locked||LocalSessionGuard.Covered)return;busy=true;RefreshView();
        try{await command();}catch(OperationCanceledException){}
        catch(Exception error)when(error is not OutOfMemoryException){if(!IsDisposed)MessageBox.Show(this,I18n.Display(error.Message),"WebDAV");}
        finally{busy=false;if(!IsDisposed)RefreshView();}
    }
    private void Adapters()
    {
        var old=(adapter.SelectedItem as AdapterChoice)?.Adapter;adapter.Items.Clear();
        foreach(var link in Engine.DeviceLinkAdapters())adapter.Items.Add(new AdapterChoice(link));
        if(adapter.Items.Count>0)adapter.SelectedIndex=0;
        if(old!=null)for(int i=0;i<adapter.Items.Count;i++)
            if(adapter.Items[i] is AdapterChoice choice && choice.Adapter.Id==old.Id && choice.Adapter.Address==old.Address){adapter.SelectedIndex=i;break;}
    }
    private void Profiles(string? selected=null)
    {
        selected??=(profiles.SelectedItem as ProfileChoice)?.Profile.Id;profiles.Items.Clear();
        foreach(var item in engine.WebDavProfiles())profiles.Items.Add(new ProfileChoice(item));
        if(profiles.Items.Count>0)profiles.SelectedIndex=0;
        if(selected!=null)for(int i=0;i<profiles.Items.Count;i++)
            if(profiles.Items[i] is ProfileChoice choice && choice.Profile.Id==selected){profiles.SelectedIndex=i;break;}
    }
    private void RenderFiles()
    {
        files.Items.Clear();var jobs=engine.Snapshot().Jobs;
        foreach(string item in items)files.Items.Add(new Selection(item,Path.GetFileName(jobs.FirstOrDefault(job=>job.Id==item)?.File??item),0));
        foreach(string path in paths)files.Items.Add(new Selection(path,Path.GetFileName(path),1));
        foreach(string folder in folders)files.Items.Add(new Selection(folder,folder,2));
    }
    private void ChooseFiles()
    {
        using var dialog=new OpenFileDialog{Multiselect=true};
        if(dialog.ShowDialog(this)!=DialogResult.OK)return;
        foreach(var path in dialog.FileNames)if(items.Count+paths.Count+folders.Count<32 && !paths.Contains(path,StringComparer.OrdinalIgnoreCase))paths.Add(path);
        RenderFiles();
    }
    private void ChooseFolder()
    {
        using var dialog=new FolderBrowserDialog{};
        if(dialog.ShowDialog(this)==DialogResult.OK && items.Count+paths.Count+folders.Count<32 && !folders.Contains(dialog.SelectedPath))folders.Add(dialog.SelectedPath);
        RenderFiles();
    }
    private void ChooseDirectory(TextBox target)
    {using var dialog=new FolderBrowserDialog{SelectedPath=target.Text};if(dialog.ShowDialog(this)==DialogResult.OK)target.Text=dialog.SelectedPath;}
    private void Remove()
    {
        foreach(var item in files.SelectedItems.Cast<Selection>().ToArray())
            if(item.Kind==0)items.Remove(item.Value);else if(item.Kind==1)paths.Remove(item.Value);else folders.Remove(item.Value);
        RenderFiles();
    }
    private async Task Start()
    {
        var selected=(adapter.SelectedItem as AdapterChoice)?.Adapter??throw new FormatException(I18n.Get("Select a local adapter.", "acd80439d2b0"));
        var request=new WebDavServerRequest(selected.Address,peer.Text,items.ToArray(),paths.ToArray(),folders.ToArray(),
            receive.Checked?directory.Text:null,(int)port.Value,(int)minutes.Value,(long)maximum.Value*1048576,selected.Id,Discovery:discovery.Checked,
            ExtendedWrites:receive.Checked&&extendedWrites.Checked);
        var review=engine.PreviewWebDavServer(request);
        string prompt=review.Entries.Count(item=>!item.Directory)+(" " + I18n.Get("Files for:", "830e0022f8bd") + " ")+review.Peer+" freigeben"+
            (review.ExtendedWrites?(" " + I18n.Get("and manage uploads in the temporary writing area?", "bd2873ccf9e8")):review.Receive?(" " + I18n.Get("and received confirmed uploads?", "fdabee2d355b")):"?");
        if(review.ExtendedWrites)prompt+=("\n" + I18n.Get("Finished files are stored in the download history after the local transfer.", "279d71b135e6"));
        if(Confirm(prompt))
            await engine.StartWebDavServer(request with{Revision=review.Revision,Confirm=true},lifetime.Token);
    }
    private async Task PublishStaged()
    {
        var view=engine.WebDavCurrent();
        if(view.Id==null||!view.ExtendedWrites||view.State!="active")return;
        using var dialog=new Form();ServicesWindow.Style(dialog,I18n.Get("Prepared WebDAV files and folders", "17f10c3cb8fd"),new Size(800,420));
        var table=new ListView{View=View.Details,Dock=DockStyle.Fill,FullRowSelect=true,MultiSelect=false,AccessibleName=I18n.Get("Prepared WebDAV files and folders", "17f10c3cb8fd")};
        table.Columns.Add("Name",350);table.Columns.Add("Bytes",130);table.Columns.Add("Status",220);
        var choose=MainWindow.Button(I18n.Get("Apply …", "57ebd15b1ef2"),true);choose.Enabled=false;
        var refresh=MainWindow.Button(I18n.Get("Refresh", "96bf0098166f"));
        void Render()
        {
            table.Items.Clear();
            var current=engine.WebDavCurrent();
            foreach(var tree in engine.WebDavStagedTrees())
                table.Items.Add(new ListViewItem([tree.Name,tree.Bytes.ToString("N0"),
                    (tree.Locked?I18n.Get("Not yet closed", "ed0faa4ec9e0"):I18n.Get("File for takeover", "8329d615f3aa"))+" · "+tree.Files.Count(item=>!item.Directory)+(" " + I18n.Get("Files", "09cce161bf4c"))]){Tag=tree});
            foreach(var item in current.Staged??[])
                table.Items.Add(new ListViewItem([item.Name,item.Bytes.ToString("N0"),item.Locked?I18n.Get("Not yet closed", "ed0faa4ec9e0"):I18n.Get("Ready to take over", "1aec05ff3d98")]){Tag=item});
            choose.Enabled=false;
        }
        table.SelectedIndexChanged+=(_,_)=>choose.Enabled=table.SelectedItems.Count==1&&
            table.SelectedItems[0].Tag is WebDavStagedFile{Locked:false} or WebDavStagedTree{Locked:false};
        choose.Click+=(_,_)=>{if(choose.Enabled)dialog.DialogResult=DialogResult.OK;};
        refresh.Click+=(_,_)=>Render();
        var buttons=Bar(choose,refresh);buttons.Dock=DockStyle.Bottom;dialog.Controls.Add(table);dialog.Controls.Add(buttons);Render();
        if(dialog.ShowDialog(this)!=DialogResult.OK||table.SelectedItems.Count!=1)return;
        if(table.SelectedItems[0].Tag is WebDavStagedFile file&&Confirm(file.Name+" mit "+file.Bytes.ToString("N0")+(" " + I18n.Get("Add bytes to the download history?", "0efdf5d13cd8"))))
            await engine.PublishWebDav(new(view.Id,file.Id,file.Revision,true),lifetime.Token);
        else if(table.SelectedItems[0].Tag is WebDavStagedTree tree&&PrivateFolderTransferDialog.Confirm(this,"WebDAV",I18n.Get("Own release", "dfcb04f7ddaf"),false,
            tree.LocalTarget,tree.Name,tree.Bytes,false,
            tree.Files.Select(item=>(item.Name,item.Directory,item.Bytes,item.Sha256??"")),"The entire prepared folder is taken over together.",
            I18n.Get("Take over the folder", "fe3a16defaf3")))
        {
            var result=await engine.PublishWebDavTree(new(view.Id,tree.Name,tree.Revision,true),lifetime.Token);
            if(result.Issue!=null&&!IsDisposed)MessageBox.Show(this,result.Issue+(result.RecoveryDirectory!=null?"\r\n"+result.RecoveryDirectory:""),"WebDAV");
        }
    }
    private void Access()
    {
        var current=engine.WebDavCurrent();if(current.Id==null || !Confirm(I18n.Get("Show access data for active WebDAV sharing?", "5aba81012fd1")))return;
        var credentials=engine.WebDavAccess(new(current.Id,true));
        using var dialog=new Form();ServicesWindow.Style(dialog,I18n.Get("WebDAV access", "b525347cc357"),new Size(720,250));
        var grid=Grid(4);grid.Padding=new Padding(10);
        foreach(var item in new[]{(I18n.Get("Address", "79e5cf20de0b"),credentials.Address),(I18n.Get("Username", "fc309e30dbbe"),credentials.User),(I18n.Get("Password", "a36c101570cc"),credentials.Password),("SHA-256",credentials.Fingerprint)}.Select((x,i)=>(x,i)))
        {
            var value=new TextBox{Text=item.x.Item2,ReadOnly=true,Dock=DockStyle.Fill,AccessibleName=item.x.Item1};
            Row(grid,item.i,item.x.Item1,WithButton(value,Button(I18n.Get("Copy", "472050b730a6"),()=>Clipboard.SetText(value.Text))));
        }
        dialog.Controls.Add(grid);dialog.ShowDialog(this);
    }
    private void Approve(bool yes)=>Safe(()=>
    {
        var current=engine.WebDavCurrent();
        if(current.Id!=null && current.Offer is {} pending && Confirm(yes?"Upload "+pending.File+(" " + I18n.Get("accept?", "ce245acc209f")):I18n.Get("Reject the upload?", "781ccbcf8331")))
            engine.ApproveWebDav(new(current.Id,pending.Id,pending.Revision,yes,true));
    });
    private WebDavProfileView SelectedProfile()=>(profiles.SelectedItem as ProfileChoice)?.Profile??throw new FormatException(I18n.Get("Select a stored WebDAV server.", "9852c992c9a1"));
    private WebDavEntry? SelectedRemote()=>remote.SelectedItems.Count==1?remote.SelectedItems[0].Tag as WebDavEntry:null;
    private void EditProfile(bool edit)
    {
        var previous=edit?SelectedProfile():null;
        using var dialog=new Form();ServicesWindow.Style(dialog,"WebDAV-Server",new Size(780,445));var grid=Grid(9);grid.Padding=new Padding(10);
        var network=new ComboBox{Dock=DockStyle.Fill,DropDownStyle=ComboBoxStyle.DropDownList,AccessibleName="WebDAV-Netzwerkadapter"};
        foreach(var item in Engine.DeviceLinkAdapters())network.Items.Add(new AdapterChoice(item));if(network.Items.Count>0)network.SelectedIndex=0;
        for(int i=0;i<network.Items.Count;i++)if(network.Items[i] is AdapterChoice item &&
            (previous!=null&&item.Adapter.Id==previous.AdapterId&&item.Adapter.Address==previous.Adapter||
             previous==null&&discovered!=null&&item.Adapter.Id==discovered.AdapterId&&item.Adapter.Address==discovered.Adapter))
        {network.SelectedIndex=i;break;}
        var label=new TextBox{Dock=DockStyle.Fill,Text=previous?.Name??discovered?.Name??"WebDAV",AccessibleName=I18n.Get("Profile name", "3f5b0786ba85")};
        var host=new TextBox{Dock=DockStyle.Fill,Text=previous?.Peer??peer.Text,AccessibleName="Server-IP"};
        var number=new NumericUpDown{Minimum=1,Maximum=65535,Value=previous?.Port??discovered?.Port??443,Width=100,AccessibleName="HTTPS-Port"};
        var root=new TextBox{Dock=DockStyle.Fill,Text=previous?.Root??discovered?.Path??"/",AccessibleName=I18n.Get("WebDAV root folder", "cd5d7e4dac57")};
        var user=new TextBox{Dock=DockStyle.Fill,Text=previous?.User??"",AccessibleName=I18n.Get("Username", "fc309e30dbbe")};
        var secret=new TextBox{Dock=DockStyle.Fill,UseSystemPasswordChar=true,PlaceholderText=previous?.HasPassword==true?I18n.Get("Keep the stored password", "86ab14cae475"):"",
            AccessibleName=I18n.Get("WebDAV password", "1413bb12fd51")};
        var pin=new TextBox{Dock=DockStyle.Fill,Text=previous?.Fingerprint??"",AccessibleName=I18n.Get("Confirmed WebDAV fingerprint", "14300e31a527")};
        var probe=MainWindow.Button(I18n.Get("Retrieve certificate …", "09f484bc3d5f"));var save=MainWindow.Button(I18n.Get("Save", "f6b2ff39f540"),true);var clear=new CheckBox{Text=I18n.Get("Remove the stored password", "71f2560b249e"),AutoSize=true};
        Row(grid,0,"Name",label);Row(grid,1,"Adapter",network);Row(grid,2,"Server-IP",host);Row(grid,3,"HTTPS-Port",number);Row(grid,4,I18n.Get("Parent folder", "af296461a45b"),root);
        Row(grid,5,I18n.Get("Username", "fc309e30dbbe"),user);Row(grid,6,I18n.Get("Password", "a36c101570cc"),WithButton(secret));Row(grid,7,"SHA-256",WithButton(pin,probe));Row(grid,8,"",Bar(save,clear));
        dialog.Controls.Add(grid);
        LocalLinkAdapter Link()=>(network.SelectedItem as AdapterChoice)?.Adapter??throw new FormatException(I18n.Get("Select an adapter.", "d9370e2ff67c"));
        probe.Click+=async(_,_)=>
        {
            if(!Confirm(I18n.Get("Retrieve certificate of this WebDAV server without access data?", "dfb8d92960e4")))return;
            probe.Enabled=false;
            try
            {
                var link=Link();var certificate=await engine.ProbeWebDav(new(link.Address,host.Text,(int)number.Value,link.Id,true),lifetime.Token);
                if(!dialog.IsDisposed && MessageBox.Show(dialog,"SHA-256 "+certificate.Fingerprint+"\r\n"+certificate.Subject+
                    ("\r\n" + I18n.Get("Does this fingerprint match your server?", "977179e28bf0")),"WebDAV",MessageBoxButtons.YesNo,MessageBoxIcon.Question)==DialogResult.Yes)
                    pin.Text=certificate.Fingerprint;
            }
            catch(OperationCanceledException){}
            catch(Exception error)when(error is not OutOfMemoryException){if(!dialog.IsDisposed)MessageBox.Show(dialog,error.Message,"WebDAV");}
            finally{if(!dialog.IsDisposed)probe.Enabled=true;}
        };
        save.Click+=(_,_)=>Safe(()=>
        {
            var link=Link();if(!Confirm(I18n.Get("Save WebDAV access for this server address and fingerprint?", "4bc1d33ee8bb")))return;
            var profile=engine.SaveWebDavProfile(new(label.Text,link.Address,host.Text,pin.Text,root.Text,(int)number.Value,user.Text,
                clear.Checked?"":secret.Text.Length==0?null:secret.Text,previous?.Id,link.Id,true));
            secret.Clear();Profiles(profile.Id);dialog.DialogResult=DialogResult.OK;
        });
        dialog.ShowDialog(this);secret.Clear();
    }
    private void ForgetProfile()
    {
        var profile=SelectedProfile();if(Confirm((I18n.Get("WebDAV Profile", "dea319a39434") + " ")+profile.Name+(" " + I18n.Get("Remove?", "abca84ec5316")))){engine.ForgetWebDavProfile(new(profile.Id,true));Profiles();}
    }
    private async Task List()
    {
        var profile=SelectedProfile();string path=remotePath.Text;
        if(!Confirm((I18n.Get("WebDAV folder", "564ef2c2b403") + " ")+path+" auf "+profile.Name+(" " + I18n.Get("Retrieve?", "2af09aad376e"))))return;
        await RefreshRemote(profile,path);
    }
    private async Task RefreshRemote(WebDavProfileView profile,string path)
    {
        var entries=await engine.ListWebDav(new(profile.Id,path,true),lifetime.Token);remote.Items.Clear();
        foreach(var entry in entries)remote.Items.Add(new ListViewItem([entry.Name,entry.Directory?I18n.Get("Folder", "33029ba1208b"):I18n.Get("File", "e9028a569297"),entry.Bytes?.ToString("N0")??"",
            entry.Modified?.ToLocalTime().ToString("g")??""]){Tag=entry});
    }
    private async Task EditRemote()
    {
        var profile=SelectedProfile();
        using var dialog=new WebDavEditDialog(profile,remotePath.Text,SelectedRemote(),engine.WebDavRemoteLocks());
        if(dialog.ShowDialog(this)!=DialogResult.OK||dialog.Request is not {} request)return;
        var review=await engine.PreviewWebDavEdit(request,lifetime.Token);
        string question=(I18n.Get("WebDAV file operation for", "17be3909b30e") + " ")+profile.Name+(" " + I18n.Get("Confirming?", "522aa13e00bd") + "\n")+review.Path+
            (review.Destination!=null?("\n" + I18n.Get("Destination:", "7dc0e2250a29") + " ")+review.Destination:"")+("\n" + I18n.Get("Resources concerned:", "a6ce9d6f66fd") + " ")+review.Resources+
            (review.ExistingDestinationResources>0?("\n" + I18n.Get("Existing target resources:", "eb32a54ef9a2") + " ")+review.ExistingDestinationResources:"");
        if(request.Operation=="delete")question+=("\n" + I18n.Get("The selected resources are deleted on the server.", "2ba154250119"));
        if(Confirm(question))
        {
            await engine.ExecuteWebDavEdit(request with{Revision=review.Revision},lifetime.Token);
            await RefreshRemote(profile,remotePath.Text);
        }
    }
    private void Download(WebDavEntry entry)
    {
        if(entry.Directory)return;
        var profile=SelectedProfile();var request=new WebDavFileRequest(profile.Id,entry.Path,downloadDirectory.Text,Bytes:entry.Bytes,ETag:entry.ETag,
            MaximumBytes:entry.Bytes.HasValue?Math.Max(1,entry.Bytes.Value):(long)maximum.Value*1048576);
        var review=engine.PreviewWebDavFile(request);
        if(Confirm(review.Name+" von "+profile.Name+(" " + I18n.Get("Downloading?", "54489d3944f2"))))engine.StartWebDavFile(request with{Confirm=true,Revision=review.Revision});
    }
    private void Upload()
    {
        var profile=SelectedProfile();using var dialog=new OpenFileDialog();
        if(dialog.ShowDialog(this)!=DialogResult.OK)return;
        string path=remotePath.Text.TrimEnd('/')+"/"+Uri.EscapeDataString(Path.GetFileName(dialog.FileName));
        var request=new WebDavFileRequest(profile.Id,path,LocalPath:dialog.FileName,MaximumBytes:Math.Max(1,new FileInfo(dialog.FileName).Length));
        var review=engine.PreviewWebDavFile(request);
        if(Confirm(review.Name+" an "+profile.Name+(" " + I18n.Get("Send?", "47309a3c0ad4"))))engine.StartWebDavFile(request with{Confirm=true,Revision=review.Revision});
    }
    private async Task TransferTree(bool sending)
    {
        var profile=SelectedProfile();
        string remoteFolder=sending?remotePath.Text:SelectedRemote() is {Directory:true} selected?selected.Path:remotePath.Text;
        var choice=PrivateFolderTransferDialog.Choose(this,"WebDAV",sending,remoteFolder,WebDavProtocol.PathName(remoteFolder).Split('/')[^1],
            downloadDirectory.Text,maximum.Value);
        if(choice==null)return;
        string target=choice.TargetName;
        if(sending)remoteFolder=remoteFolder.TrimEnd('/')+"/"+Uri.EscapeDataString(target)+"/";
        if(!Confirm((I18n.Get("Folder and file list on", "b66385ec8052") + " ")+profile.Name+(" " + I18n.Get("For the preview?", "66a31601e7aa"))))return;
        var request=new WebDavTreeRequest(profile.Id,remoteFolder,choice.LocalDirectory,sending,sending?null:target,choice.MaximumBytes,choice.VerifyUpload,Confirm:true);
        var review=await engine.PreviewWebDavTree(request,lifetime.Token);
        if(PrivateFolderTransferDialog.Confirm(this,"WebDAV",profile.Name,sending,review.LocalTarget,review.RemotePath,review.TotalBytes,review.VerifyUpload,
            review.Entries.Select(entry=>(entry.Name,entry.Directory,entry.Bytes,entry.StrongVersion?"ETag":"")),
            review.WithoutStrongVersion>0?review.WithoutStrongVersion+(" " + I18n.Get("Files without strong server version proof.", "23557ee9ada2")):null))
            await engine.StartWebDavTree(request with{Revision=review.Revision},lifetime.Token);
    }
    private void History()
    {
        using var dialog=new Form();ServicesWindow.Style(dialog,I18n.Get("WebDAV history", "ae87ee2b6898"),new Size(850,420));
        var list=new ListView{Dock=DockStyle.Fill,View=View.Details,FullRowSelect=true,AccessibleName=I18n.Get("WebDAV transmission history", "e29a0a93bdb5")};
        list.Columns.Add(I18n.Get("Time", "74f24931f4dc"),140);list.Columns.Add(I18n.Get("File", "e9028a569297"),250);list.Columns.Add(I18n.Get("Direction", "73ea47c950ba"),90);list.Columns.Add(I18n.Get("Peer", "6d1e0765218a"),145);list.Columns.Add("Status",150);
        foreach(var receipt in engine.WebDavHistory())list.Items.Add(new ListViewItem([receipt.Finished.ToLocalTime().ToString("g"),
            receipt.File?.Name??receipt.TreeTarget??"",receipt.Direction=="send"?I18n.Get("Send", "079bef4e232f"):I18n.Get("Receiving", "8e6e9ad4d24a"),receipt.Peer,
            receipt.State+(receipt.Files!=null?" · "+receipt.Files.Length+(" " + I18n.Get("Files", "09cce161bf4c")):"")]){Tag=receipt});
        list.DoubleClick+=(_,_)=>
        {
            if(list.SelectedItems.Count!=1||list.SelectedItems[0].Tag is not WebDavReceipt receipt)return;
            PrivateFolderTransferDialog.Receipt(dialog,"WebDAV",receipt.State,receipt.TreeTarget,receipt.Issue,receipt.Staging,
                receipt.Files??(receipt.File==null?[]:[receipt.File]));
        };
        dialog.Controls.Add(list);dialog.ShowDialog(this);
    }
    internal static string Describe(WebDavServerStatus server,WebDavFileStatus client)=>
        client.State is "connecting" or "preparing" or "sending" or "receiving" or "verifying" or "publishing"?(client.Tree?(I18n.Get("Folders ·", "7fdba01e37ad") + " "):(I18n.Get("File ·", "d1e19bb451a7") + " "))+client.Name:
        server.State=="active"?server.Files+(" " + I18n.Get("Files ·", "ecc4b8a1c48d") + " ")+server.CompletedUploads+" Uploads":server.Issue??client.Issue??"Ready";
    private void RefreshView()
    {
        if(IsDisposed || LocalUsers.Locked || LocalSessionGuard.Covered)return;
        try
        {
            var server=engine.WebDavCurrent();var client=engine.WebDavFileCurrent();bool active=server.State=="active",
                working=client.State is "connecting" or "preparing" or "sending" or "receiving" or "verifying" or "publishing";
            address.Text=server.Address??"";fingerprint.Text=server.Fingerprint??"";offer.Text=server.Offer is {} pending?
                pending.File+" · "+pending.Bytes.ToString("N0")+" Bytes":"";
            serverStatus.Text=server.Issue??(active?server.Files+(" " + I18n.Get("Files ·", "ecc4b8a1c48d") + " ")+server.CompletedUploads+" Uploads · "+server.SentBytes.ToString("N0")+(" " + I18n.Get("Bytes sent", "d9d4d4c86de5"))+PrivateShareWindow.DiscoveryStatus(server.Discovery):"Ready");
            if(active&&server.ExtendedWrites)serverStatus.Text+=" · "+(server.Staged?.Length??0)+(" " + I18n.Get("prepared ·", "7506dc77646d") + " ")+server.Locks+(" " + I18n.Get("Locking", "862ff2652101"));
            start.Enabled=!active&&!busy;stop.Enabled=access.Enabled=active&&!busy;accept.Enabled=reject.Enabled=server.Offer!=null;
            discovery.Enabled=!active&&!busy;
            extendedWrites.Enabled=receive.Checked&&!active&&!busy;staged.Enabled=active&&server.ExtendedWrites&&!busy;
            bool selected=profiles.SelectedItem!=null;
            open.Enabled=up.Enabled=selected&&!busy;upload.Enabled=selected&&!working&&!busy;
            editRemote.Enabled=selected&&!busy;
            download.Enabled=selected&&!working&&!busy&&SelectedRemote() is {Directory:false};abort.Enabled=working;
            downloadTree.Enabled=selected&&!working&&!busy;uploadTree.Enabled=selected&&!working&&!busy;
            clientStatus.Text=(client.Issue??client.State)+(client.Name==null?"":" · "+client.Name)+
                (client.Tree?" · "+client.FilesCompleted+"/"+client.TotalFiles+(" " + I18n.Get("Files", "09cce161bf4c")):"")+
                (client.CurrentFile!=null?" · "+client.CurrentFile:"")+(client.Staging!=null&&!working?(" " + I18n.Get("· Intermediate folder:", "a9be112c96c6") + " ")+client.Staging:"");
            progress.Value=client.Total>0?(int)Math.Clamp(client.Bytes*1000d/client.Total.Value,0,1000):client.State is "received" or "sent"?1000:0;
        }
        catch(Exception error)when(error is not OutOfMemoryException){serverStatus.Text=I18n.Display(error.Message);}
    }
}
