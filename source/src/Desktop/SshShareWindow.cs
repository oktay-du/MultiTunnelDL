using MultiTunnelDL.Core;

internal sealed class SshShareWindow:Form
{
    private sealed record AdapterChoice(LocalLinkAdapter Adapter)
    {public override string ToString()=>Adapter.Name+" · "+Adapter.Address;}
    private sealed record Selection(string Value,string Name,int Kind){public override string ToString()=>Name;}
    private readonly Engine engine;
    private readonly List<string> jobs=[],paths=[],folders=[];
    private readonly ComboBox adapters=new(){DropDownStyle=ComboBoxStyle.DropDownList,Width=310,AccessibleName="SSH-Freigabeadapter"};
    private readonly TextBox peer=new(){Width=160,PlaceholderText=I18n.Get("Device IP", "2f7a6e8e721c"),AccessibleName=I18n.Get("SSH counterpart", "b11a95a749a5")};
    private readonly NumericUpDown port=new(){Minimum=0,Maximum=65535,Value=0,Width=90,AccessibleName="SSH-Port"};
    private readonly NumericUpDown minutes=new(){Minimum=1,Maximum=120,Value=15,Width=65,AccessibleName="SSH-Freigabedauer"};
    private readonly NumericUpDown maximum=new(){Minimum=1,Maximum=1048576,Value=1024,Width=90,AccessibleName=I18n.Get("SSH reception limit in MiB", "2be021844ee0")};
    private readonly CheckBox receive=new(){Text=I18n.Get("Received files", "16c6b0b8a677"),AutoSize=true};
    private readonly CheckBox packages=new(){Text=I18n.Get("Accept folder packages", "b580cb24c4b9"),AutoSize=true,AccessibleDescription=I18n.Get("Take over full folders with a common confirmation.", "e92f7edb838f")};
    private readonly CheckBox manual=new(){Text=I18n.Get("Take over files later", "991222f32e56"),Checked=true,AutoSize=true};
    private readonly CheckBox scp=new(){Text=I18n.Get("Authorisation of SCP", "4328b629441f"),Checked=true,AutoSize=true};
    private readonly CheckBox discovery=new(){Text=I18n.Get("Findable for selected counterpart", "f6b77f290d86"),AutoSize=true};
    private readonly CheckBox requireKey=new(){Text=I18n.Get("Allow only client keys", "86954d55f035"),AutoSize=true};
    private readonly TextBox clientKey=new(){Dock=DockStyle.Fill,PlaceholderText=I18n.Get("Optional client SHA-256 fingerprint", "ade33d7733be"),AccessibleName=I18n.Get("SSH client key fingerprint", "12f8dbe294f9")};
    private readonly TextBox directory=new(){Dock=DockStyle.Fill,ReadOnly=true,AccessibleName=I18n.Get("SSH receiving folder", "3fb1c73343ec")};
    private readonly ListBox selected=new(){Dock=DockStyle.Fill,SelectionMode=SelectionMode.MultiExtended,AccessibleName=I18n.Get("Own SSH share files", "771cb29b534a")};
    private readonly ListView staged=new(){Dock=DockStyle.Fill,View=View.Details,FullRowSelect=true,MultiSelect=false,AccessibleName=I18n.Get("Prepared SSH files", "cd5184026a0a")};
    private readonly TextBox address=new(){Dock=DockStyle.Fill,ReadOnly=true,AccessibleName=I18n.Get("SSH release address", "ad5a5b5e2e58")};
    private readonly TextBox fingerprint=new(){Dock=DockStyle.Fill,ReadOnly=true,AccessibleName=I18n.Get("SSH host key", "920a2c93da47")};
    private readonly TextBox offer=new(){Dock=DockStyle.Fill,ReadOnly=true,AccessibleName="SSH-Dateiangebot"};
    private readonly Label status=new(){Dock=DockStyle.Fill,Height=40,UseMnemonic=false,AccessibleName=I18n.Get("SSH Release Status", "46ea9e1f66a3")};
    private readonly Button start=MainWindow.Button(I18n.Get("Start release …", "a388430b5225"),true),stop=MainWindow.Button(I18n.Get("Exit", "60935a92d7da")),access=MainWindow.Button(I18n.Get("Show access …", "11fd5e8cb3d9")),
        approve=MainWindow.Button(I18n.Get("Acceptance", "3d9ac3f1c8e7"),true),reject=MainWindow.Button(I18n.Get("Decline", "7be75ced7162")),publish=MainWindow.Button(I18n.Get("Receive file …", "ea6c087af4cd"),true);
    private readonly CancellationTokenSource lifetime=new();
    private readonly System.Windows.Forms.Timer timer=new(){Interval=350};
    private readonly Control[] editable;
    private readonly bool runtime;
    private string[] revisions=[];
    private bool busy;
    internal SshShareWindow(Engine engine,IEnumerable<string>? ids=null,WindowsDirectEndpoint? endpoint=null)
    {
        this.engine=engine;jobs.AddRange((ids??[]).Take(32));runtime=Engine.SshShareRuntimeAvailable();
        ServicesWindow.Style(this,"SFTP-/SCP-Dateifreigabe",new Size(1030,730));MinimumSize=new Size(700,500);
        var layout=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=1,RowCount=4,Padding=new Padding(10)};
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));layout.RowStyles.Add(new RowStyle(SizeType.Percent,100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        Button refresh=Button(I18n.Get("Refresh", "96bf0098166f"),Adapters),chooseDirectory=Button(I18n.Get("Folder …", "779b440cbf2e"),ChooseDirectory);
        var setup=Grid(6);
        Row(setup,0,"Adapter",Bar(adapters,refresh));Row(setup,1,I18n.Get("Peer", "6d1e0765218a"),Bar(peer,new Label{Text=I18n.Get("TCP port (0 automatic)", "2cb61ed85009"),AutoSize=true},port));
        Row(setup,2,I18n.Get("Duration and size", "6b203ff42e47"),Bar(minutes,new Label{Text=I18n.Get("Minutes", "135cc4d303fb"),AutoSize=true},maximum,new Label{Text="MiB",AutoSize=true},receive,manual,packages));
        Row(setup,3,I18n.Get("Protocols", "b4026e97bc84"),Bar(scp,discovery,requireKey));Row(setup,4,I18n.Get("Client keys", "5d611486bb2c"),clientKey);
        Row(setup,5,I18n.Get("Receiving folders", "9840d0dec9d2"),WithButtons(directory,chooseDirectory));layout.Controls.Add(setup,0,0);
        var middle=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=2,RowCount=1};
        middle.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,45));middle.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,55));
        var sendGroup=new GroupBox{Text=I18n.Get("Own files and folders", "a8ad6d0bf77f"),Dock=DockStyle.Fill};
        Button addFile=Button(I18n.Get("Files …", "694a22f7c5b8"),ChooseFiles),addFolder=Button(I18n.Get("Folder …", "779b440cbf2e"),ChooseFolder),remove=Button(I18n.Get("Remove", "3828375a2d45"),Remove);
        var actions=Bar(addFile,addFolder,remove);actions.Dock=DockStyle.Bottom;sendGroup.Controls.Add(selected);sendGroup.Controls.Add(actions);
        var stagedGroup=new GroupBox{Text=I18n.Get("Prepared reception files", "3f6700a68df3"),Dock=DockStyle.Fill};
        staged.Columns.Add(I18n.Get("Path", "be2fbefc5c27"),255);staged.Columns.Add("Bytes",100);staged.Columns.Add("Status",110);publish.Dock=DockStyle.Bottom;
        stagedGroup.Controls.Add(staged);stagedGroup.Controls.Add(publish);middle.Controls.Add(sendGroup,0,0);middle.Controls.Add(stagedGroup,1,0);layout.Controls.Add(middle,0,1);
        layout.Controls.Add(Bar(start,stop,access,Button(I18n.Get("History …", "5fb2f7b7bbf3"),History)),0,2);
        var bottom=Grid(4);Row(bottom,0,I18n.Get("Address", "79e5cf20de0b"),address);Row(bottom,1,I18n.Get("SHA-256 host key", "8b5195f6ab62"),fingerprint);
        Row(bottom,2,"Dateiangebot",WithButtons(offer,approve,reject));Row(bottom,3,"Status",status);layout.Controls.Add(bottom,0,3);Controls.Add(layout);
        editable=[adapters,refresh,peer,port,minutes,maximum,receive,manual,packages,scp,discovery,requireKey,clientKey,chooseDirectory,selected,addFile,addFolder,remove];
        receive.CheckedChanged+=(_,_)=>RefreshView();
        start.Click+=async(_,_)=>await Run(Start);stop.Click+=async(_,_)=>await Run(Stop);access.Click+=(_,_)=>Safe(Access);
        approve.Click+=(_,_)=>Safe(()=>Approve(true));reject.Click+=(_,_)=>Safe(()=>Approve(false));publish.Click+=async(_,_)=>await Run(Publish);
        staged.SelectedIndexChanged+=(_,_)=>PublishEnabled();
        Adapters();RenderFiles();
        if(endpoint!=null)
        {
            for(int i=0;i<adapters.Items.Count;i++)if(adapters.Items[i] is AdapterChoice entry&&entry.Adapter.Id==endpoint.AdapterId&&entry.Adapter.Address==endpoint.Adapter)
            {adapters.SelectedIndex=i;break;}
            peer.Text=endpoint.Peer;
        }
        directory.Text=Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        timer.Tick+=(_,_)=>RefreshView();timer.Start();RefreshView();
        FormClosed+=(_,_)=>{timer.Stop();timer.Dispose();lifetime.Cancel();lifetime.Dispose();};
    }
    private static TableLayoutPanel Grid(int rows)
    {
        var grid=new TableLayoutPanel{Dock=DockStyle.Fill,AutoSize=true,ColumnCount=2,RowCount=rows};
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,155));grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));return grid;
    }
    private static void Row(TableLayoutPanel grid,int row,string title,Control control)
    {grid.Controls.Add(new Label{Text=title,AutoSize=true,Anchor=AnchorStyles.Left},0,row);grid.Controls.Add(control,1,row);}
    private static FlowLayoutPanel Bar(params Control[] controls)
    {var panel=new FlowLayoutPanel{Dock=DockStyle.Fill,AutoSize=true,WrapContents=true};panel.Controls.AddRange(controls);return panel;}
    private static TableLayoutPanel WithButtons(Control input,params Button[] buttons)
    {
        var grid=new TableLayoutPanel{Dock=DockStyle.Fill,AutoSize=true,ColumnCount=buttons.Length+1};grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
        grid.Controls.Add(input,0,0);for(int i=0;i<buttons.Length;i++){grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));grid.Controls.Add(buttons[i],i+1,0);}
        return grid;
    }
    private Button Button(string caption,Action action){var button=MainWindow.Button(caption);button.Click+=(_,_)=>Safe(action);return button;}
    private bool Confirm(string question)=>!LocalUsers.Locked&&!LocalSessionGuard.Covered&&
        MessageBox.Show(this,question,"SFTP/SCP",MessageBoxButtons.YesNo,MessageBoxIcon.Question)==DialogResult.Yes;
    private void Safe(Action action)
    {
        if(busy||LocalUsers.Locked||LocalSessionGuard.Covered)return;
        try{action();}catch(Exception error)when(error is not OutOfMemoryException){MessageBox.Show(this,I18n.Display(error.Message),"SSH-Dateifreigabe");}
    }
    private async Task Run(Func<Task> action)
    {
        if(busy||LocalUsers.Locked||LocalSessionGuard.Covered)return;
        busy=true;RefreshView();
        try{await action();}catch(OperationCanceledException){}
        catch(Exception error)when(error is not OutOfMemoryException){if(!IsDisposed)MessageBox.Show(this,I18n.Display(error.Message),"SSH-Dateifreigabe");}
        finally{busy=false;if(!IsDisposed)RefreshView();}
    }
    private void Adapters()
    {
        var old=(adapters.SelectedItem as AdapterChoice)?.Adapter;adapters.Items.Clear();
        foreach(var item in Engine.DeviceLinkAdapters())adapters.Items.Add(new AdapterChoice(item));
        if(adapters.Items.Count>0)adapters.SelectedIndex=0;
        if(old!=null)for(int i=0;i<adapters.Items.Count;i++)if(adapters.Items[i] is AdapterChoice item&&item.Adapter.Id==old.Id&&item.Adapter.Address==old.Address)
        {adapters.SelectedIndex=i;break;}
    }
    private void ChooseDirectory(){using var dialog=new FolderBrowserDialog();if(dialog.ShowDialog(this)==DialogResult.OK)directory.Text=dialog.SelectedPath;}
    private void ChooseFiles()
    {
        using var dialog=new OpenFileDialog{Multiselect=true};if(dialog.ShowDialog(this)!=DialogResult.OK)return;
        paths.AddRange(dialog.FileNames.Where(value=>!paths.Contains(value)).Take(Math.Max(0,32-jobs.Count-paths.Count-folders.Count)));RenderFiles();
    }
    private void ChooseFolder()
    {
        using var dialog=new FolderBrowserDialog();
        if(dialog.ShowDialog(this)==DialogResult.OK&&jobs.Count+paths.Count+folders.Count<32&&!folders.Contains(dialog.SelectedPath))folders.Add(dialog.SelectedPath);
        RenderFiles();
    }
    private void RenderFiles()
    {
        selected.Items.Clear();var snapshot=engine.Snapshot().Jobs;
        foreach(string id in jobs)
        {
            var item=snapshot.FirstOrDefault(value=>value.Id==id);
            if(item!=null)selected.Items.Add(new Selection(id,Path.GetFileName(item.File),0));
        }
        foreach(string path in paths)selected.Items.Add(new Selection(path,Path.GetFileName(path),1));
        foreach(string path in folders)selected.Items.Add(new Selection(path,path,2));
    }
    private void Remove()
    {
        foreach(var item in selected.SelectedItems.Cast<Selection>().ToArray())
            if(item.Kind==0)jobs.Remove(item.Value);else if(item.Kind==1)paths.Remove(item.Value);else folders.Remove(item.Value);
        RenderFiles();
    }
    private async Task Start()
    {
        var adapter=(adapters.SelectedItem as AdapterChoice)?.Adapter??throw new FormatException(I18n.Get("Select local adapter.", "010b47c55003"));
        var request=new SshShareRequest(adapter.Address,peer.Text,jobs.ToArray(),paths.ToArray(),folders.ToArray(),
            receive.Checked?directory.Text:null,(int)port.Value,(int)minutes.Value,(long)maximum.Value*1048576,scp.Checked,manual.Checked,
            clientKey.Text,requireKey.Checked,discovery.Checked,adapter.Id,PackageUploads:receive.Checked&&packages.Checked);
        var review=engine.PreviewSshShare(request);
        string question=(review.AllowScp?I18n.Get("SFTP and SCP", "e4f313354997"):"SFTP")+(" " + I18n.Get("For", "cd23c4c603b3") + " ")+review.Peer+" · "+review.Minutes+(" " + I18n.Get("Release minutes?", "7f31dae4b7ea"));
        if(review.Receive)question+=("\n" + I18n.Get("Receiving:", "2f52dcc25fd4") + " ")+directory.Text+(review.ManualPublish?(" " + I18n.Get("· Take over complete files in the app.", "1efc79cd1d6e")):(" " + I18n.Get("· Confirm file offers individually.", "cebb487fe0cd")));
        if(review.PackageUploads)question+=("\n" + I18n.Get("Folder packs receive a common acknowledgement of receipt.", "99b0522486cf"));
        if(review.RequireKey)question+=("\n" + I18n.Get("The confirmed client key is required.", "c6c8aa9fb98d"));
        if(Confirm(question))await engine.StartSshShare(request with{Revision=review.Revision,Confirm=true},lifetime.Token);
    }
    private async Task Stop()
    {
        var view=engine.SshShareCurrent();
        if(view.Id!=null&&Confirm(I18n.Get("Quit SSH file sharing?", "49e6e9383daf")))await engine.StopSshShare(new(view.Id,true),lifetime.Token);
    }
    private void Access()
    {
        var current=engine.SshShareCurrent();if(current.Id==null||!Confirm(I18n.Get("Show access data of the active SSH release?", "6fe1c554ff1b")))return;
        var credentials=engine.SshShareAccess(new(current.Id,true));
        string host=credentials.Address.Contains(':')?"["+credentials.Address+"]":credentials.Address;
        string address="sftp://"+host+":"+credentials.Port.ToString()+"/";
        string openSsh="SHA256:"+Convert.ToBase64String(Convert.FromHexString(credentials.Fingerprint)).TrimEnd('=');
        using var dialog=new Form();ServicesWindow.Style(dialog,"SSH-Freigabezugang",new Size(730,285));var grid=Grid(5);grid.Padding=new Padding(10);
        int row=0;
        foreach(var (label,text) in new[]{(I18n.Get("Address", "79e5cf20de0b"),address),(I18n.Get("Users", "80033f8258eb"),credentials.User),(I18n.Get("Password", "a36c101570cc"),credentials.Password??I18n.Get("Client keys required", "505b894d18bc")),
            ("SHA-256 (Hex)",credentials.Fingerprint),("OpenSSH-SHA-256",openSsh)})
        {
            var value=new TextBox{Text=text,ReadOnly=true,Dock=DockStyle.Fill,AccessibleName=label};
            Row(grid,row++,label,WithButtons(value,Button(I18n.Get("Copy", "472050b730a6"),()=>Clipboard.SetText(value.Text))));
        }
        dialog.Controls.Add(grid);dialog.ShowDialog(this);
    }
    private void Approve(bool accept)
    {
        var view=engine.SshShareCurrent();
        if(view.Id==null||view.Offer is not {} item)return;
        bool confirmed=accept&&item.FolderFiles!=null?PrivateFolderTransferDialog.ConfirmOffer(this,"SFTP",directory.Text,item):
            Confirm((accept?(I18n.Get("Accept the file?", "8e4011bfd470") + "\n"):(I18n.Get("Reject file?", "44552852016b") + "\n"))+item.File);
        if(confirmed)
            engine.ApproveSshShare(new(view.Id,item.Id,item.Revision,accept,true));
    }
    private async Task Publish()
    {
        var view=engine.SshShareCurrent();if(view.Id==null||staged.SelectedItems.Count!=1||staged.SelectedItems[0].Tag is not PrivateShareStaged{Complete:true} item)return;
        string relative=item.Name.StartsWith("incoming/",StringComparison.OrdinalIgnoreCase)?item.Name[9..]:item.Name;
        using var dialog=new Form();ServicesWindow.Style(dialog,I18n.Get("Take over the SSH file", "a853ca14005f"),new Size(610,150));
        var grid=Grid(2);grid.Padding=new Padding(12);
        var name=new TextBox{Text=relative,Dock=DockStyle.Fill,AccessibleName=I18n.Get("Final relative file name", "4d536ada51fa")};
        var apply=MainWindow.Button(I18n.Get("Apply", "936378b371b9"),true);apply.DialogResult=DialogResult.OK;Row(grid,0,"Zieldatei",name);Row(grid,1,"",Bar(apply));dialog.Controls.Add(grid);dialog.AcceptButton=apply;
        if(dialog.ShowDialog(this)!=DialogResult.OK||!Confirm(name.Text+" mit "+item.Bytes.ToString("N0")+(" " + I18n.Get("Take bytes as a download?", "6f55c69431c3"))))return;
        await engine.PublishSshShare(new(view.Id,item.Id,item.Revision,name.Text,true),lifetime.Token);
    }
    private void History()
    {
        using var dialog=new Form();ServicesWindow.Style(dialog,I18n.Get("SSH release history", "2c99b19a1028"),new Size(790,400));
        var table=new ListView{View=View.Details,Dock=DockStyle.Fill,FullRowSelect=true,AccessibleName=I18n.Get("SSH release history", "2c99b19a1028")};
        table.Columns.Add(I18n.Get("Time", "74f24931f4dc"),145);table.Columns.Add(I18n.Get("File", "e9028a569297"),300);table.Columns.Add(I18n.Get("Direction", "73ea47c950ba"),100);table.Columns.Add("Bytes",100);table.Columns.Add("Status",125);
        foreach(var item in engine.SshShareHistory())table.Items.Add(new ListViewItem([item.Finished.ToLocalTime().ToString("g"),item.File?.Name??item.TreeTarget??"",
            item.Direction=="receive"?I18n.Get("Receiving", "8e6e9ad4d24a"):I18n.Get("Send", "079bef4e232f"),item.File?.SentBytes.ToString("N0")??item.Files?.Sum(file=>file.SentBytes).ToString("N0")??"",item.State]){Tag=item});
        table.DoubleClick+=(_,_)=>
        {
            if(table.SelectedItems.Count==1&&table.SelectedItems[0].Tag is PrivateShareReceipt receipt)
                PrivateFolderTransferDialog.Receipt(dialog,"SFTP",receipt.State,receipt.TreeTarget,receipt.Issue,receipt.Staging,
                    receipt.Files??(receipt.File==null?[]:[receipt.File]));
        };
        dialog.Controls.Add(table);dialog.ShowDialog(this);
    }
    private void PublishEnabled()=>publish.Enabled=!busy&&staged.SelectedItems.Count==1&&staged.SelectedItems[0].Tag is PrivateShareStaged{Complete:true};
    internal static string Describe(SshShareStatus view)=>view.State=="active"?view.Files+(" " + I18n.Get("Files ·", "ecc4b8a1c48d") + " ")+view.Connections+(" " + I18n.Get("SSH connections", "f03119a54f57")):
        view.Issue??"Ready";
    private void RefreshView()
    {
        if(IsDisposed||LocalUsers.Locked||LocalSessionGuard.Covered)return;
        try
        {
            var view=engine.SshShareCurrent();bool active=view.State=="active";
            foreach(var control in editable)control.Enabled=!active&&!busy;
            manual.Enabled=packages.Enabled=receive.Checked&&!active&&!busy;
            address.Text=view.Address==null?"":view.Address+":"+view.Port;fingerprint.Text=view.Fingerprint??"";
            approve.Text=view.Offer?.FolderFiles!=null?I18n.Get("Accept folders …", "ecb908207156"):I18n.Get("Accepting the file", "b7a97b929841");
            offer.Text=view.Offer is {} item?item.File+" · "+item.Bytes.ToString("N0")+" Bytes"+
                (item.FolderFiles!=null?" · "+item.FolderFiles.Count(file=>!file.Directory)+(" " + I18n.Get("Files", "09cce161bf4c")):"")+
                " · "+Math.Max(0,(int)(item.Deadline-DateTimeOffset.UtcNow).TotalSeconds)+" s":"";
            status.Text=runtime?Describe(view)+PrivateShareWindow.DiscoveryStatus(view.Discovery)+
                (view.Protocol!=null?" · "+view.Protocol:"")+(view.Issue!=null?" · "+view.Issue:""):I18n.Get("SSH release component missing", "f04cdb96b67e");
            start.Enabled=runtime&&!active&&!busy;stop.Enabled=access.Enabled=active&&!busy;
            approve.Enabled=reject.Enabled=active&&view.Offer!=null&&!busy;
            var uploads=view.Staged??[];var trees=view.Packages??[];
            string[] next=uploads.Select(value=>value.Revision+"|"+value.Complete).Concat(trees.Select(tree=>tree.Path+"|"+tree.Bytes+"|"+tree.Complete)).ToArray();
            if(!revisions.SequenceEqual(next))
            {
                string? chosen=staged.SelectedItems.Count==1?(staged.SelectedItems[0].Tag as PrivateShareStaged)?.Id:null;
                staged.BeginUpdate();staged.Items.Clear();
                foreach(var tree in trees)
                    staged.Items.Add(new ListViewItem([tree.Path,tree.Bytes.ToString("N0"),tree.Files+(" " + I18n.Get("Files ·", "ecc4b8a1c48d") + " ")+(tree.Complete?"Waiting":I18n.Get("Receiving", "8e6e9ad4d24a"))]){Tag=tree});
                foreach(var upload in uploads)
                    staged.Items.Add(new ListViewItem([upload.Name,upload.Written.ToString("N0")+" / "+upload.Bytes.ToString("N0"),
                        upload.Complete?"Complete":I18n.Get("is received", "8071f90c7510")]){Tag=upload,Selected=upload.Id==chosen});
                staged.EndUpdate();revisions=next;
            }
            PublishEnabled();
        }
        catch(Exception error)when(error is not OutOfMemoryException){status.Text=I18n.Display(error.Message);}
    }
}
