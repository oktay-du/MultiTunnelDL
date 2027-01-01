using MultiTunnelDL.Core;

internal sealed class FtpShareWindow:Form
{
    private sealed record AdapterChoice(LocalLinkAdapter Adapter)
    {public override string ToString()=>Adapter.Name+" · "+Adapter.Address;}
    private sealed record ModeChoice(string Id,string Name){public override string ToString()=>Name;}
    private sealed record Selection(string Value,int Kind,string Name){public override string ToString()=>Name;}
    private readonly Engine engine;
    private readonly List<string> items=[],paths=[],folders=[];
    private readonly ComboBox adapters=new(){DropDownStyle=ComboBoxStyle.DropDownList,Width=330,AccessibleName="FTP-Freigabeadapter"};
    private readonly TextBox peer=new(){Width=170,PlaceholderText="Gegenstellen-IP",AccessibleName=I18n.Get("FTP counterpart", "3e791e1521ac")};
    private readonly ComboBox modes=new(){DropDownStyle=ComboBoxStyle.DropDownList,Width=210,AccessibleName=I18n.Get("FTP encryption", "a097bb93fbfc")};
    private readonly NumericUpDown port=new(){Minimum=0,Maximum=65535,Value=0,Width=75,AccessibleName=I18n.Get("FTP port (0 automatic)", "17a3fe93c253")};
    private readonly NumericUpDown minutes=new(){Minimum=1,Maximum=120,Value=15,Width=65,AccessibleName=I18n.Get("Release time in minutes", "6833d37ca975")};
    private readonly NumericUpDown maximum=new(){Minimum=1,Maximum=1048576,Value=1024,Width=95,AccessibleName=I18n.Get("Maximum file size in MiB", "80e962dd9cb8")};
    private readonly CheckBox receive=new(){Text=I18n.Get("File offers received", "c15538c0509b"),AutoSize=true};
    private readonly CheckBox packages=new(){Text=I18n.Get("Accept folder packages", "b580cb24c4b9"),AutoSize=true};
    private readonly CheckBox discovery=new(){Text=I18n.Get("Findable for selected counterpart", "f6b77f290d86"),AutoSize=true};
    private readonly CheckBox activeMode=new(){Text=I18n.Get("Allow active data connection", "21c7a7392158"),AutoSize=true};
    private readonly CheckBox atomicUploads=new(){Text=I18n.Get("Uploads only after confirmed rename", "8e7357878cb3"),AutoSize=true,Checked=true};
    private readonly TextBox directory=new(){Dock=DockStyle.Fill,ReadOnly=true,AccessibleName=I18n.Get("FTP receiving folder", "fc5b46c4cc19")};
    private readonly ListBox files=new(){Dock=DockStyle.Fill,SelectionMode=SelectionMode.MultiExtended,AccessibleName="FTP-Freigabedateien"};
    private readonly TextBox address=new(){Dock=DockStyle.Fill,ReadOnly=true,AccessibleName=I18n.Get("FTP release address", "44cc471d58d7")};
    private readonly TextBox fingerprint=new(){Dock=DockStyle.Fill,ReadOnly=true,AccessibleName="FTPS-Zertifikatfingerabdruck"};
    private readonly TextBox offer=new(){Dock=DockStyle.Fill,ReadOnly=true,AccessibleName="FTP-Dateiangebot"};
    private readonly Label status=new(){Dock=DockStyle.Fill,UseMnemonic=false,AccessibleName=I18n.Get("FTP Release Status", "6e45271ff25f")};
    private readonly Button start=MainWindow.Button(I18n.Get("Start release …", "a388430b5225"),true),stop=MainWindow.Button(I18n.Get("Exit", "60935a92d7da")),access=MainWindow.Button(I18n.Get("Show access …", "11fd5e8cb3d9")),
        accept=MainWindow.Button(I18n.Get("Accept upload …", "77fd6564a4c3"),true),reject=MainWindow.Button(I18n.Get("Decline", "7be75ced7162"));
    private readonly CancellationTokenSource lifetime=new();
    private readonly System.Windows.Forms.Timer timer=new(){Interval=350};
    private bool busy;
    internal FtpShareWindow(Engine engine,IEnumerable<string>? selected=null,WindowsDirectEndpoint? endpoint=null)
    {
        this.engine=engine;items.AddRange((selected??[]).Take(32));ServicesWindow.Style(this,"FTP / FTPS-Dateifreigabe",new Size(980,620));
        MinimumSize=new Size(620,455);FormBorderStyle=FormBorderStyle.Sizable;
        var layout=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=1,RowCount=4,Padding=new Padding(10)};
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));layout.RowStyles.Add(new RowStyle(SizeType.Percent,100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));Controls.Add(layout);
        modes.Items.AddRange([new ModeChoice("explicit",I18n.Get("FTPS · explicitly", "fc859f980822")),new ModeChoice("implicit",I18n.Get("FTPS · Implicit", "762d8b0c109d")),new ModeChoice("plain",I18n.Get("FTP · unencrypted", "f2d5f189afac"))]);
        modes.SelectedIndex=0;
        var setup=Grid(4);Row(setup,0,"Adapter",Bar(adapters,Button(I18n.Get("Refresh", "96bf0098166f"),Adapters)));
        Row(setup,1,I18n.Get("Peer", "6d1e0765218a"),Bar(peer,modes,new Label{Text=I18n.Get("Port (0 automatic)", "84153c524720"),AutoSize=true},port));
        Row(setup,2,I18n.Get("Share", "3c540fe0d6fe"),Bar(minutes,new Label{Text=I18n.Get("Minutes", "135cc4d303fb"),AutoSize=true},maximum,new Label{Text="MiB",AutoSize=true},receive,packages,discovery,activeMode,atomicUploads));
        Row(setup,3,I18n.Get("Receiving folders", "9840d0dec9d2"),WithButtons(directory,Button(I18n.Get("Folder …", "779b440cbf2e"),ChooseDirectory)));layout.Controls.Add(setup,0,0);
        layout.Controls.Add(files,0,1);
        layout.Controls.Add(Bar(Button(I18n.Get("Files …", "694a22f7c5b8"),ChooseFiles),Button(I18n.Get("Add folders …", "7a77602d30ee"),ChooseFolder),Button(I18n.Get("Remove selected", "6cf3c2bfc54c"),Remove),
            start,stop,access,Button(I18n.Get("History …", "5fb2f7b7bbf3"),History)),0,2);
        var bottom=Grid(4);Row(bottom,0,I18n.Get("Address", "79e5cf20de0b"),address);Row(bottom,1,I18n.Get("Certificate SHA-256", "42f336102ece"),fingerprint);
        Row(bottom,2,"Uploadangebot",WithButtons(offer,accept,reject));Row(bottom,3,"Status",status);status.Height=44;layout.Controls.Add(bottom,0,3);
        directory.Text=Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        start.Click+=async(_,_)=>await Run(Start);
        stop.Click+=async(_,_)=>await Run(async()=>
        {var view=engine.FtpShareCurrent();if(view.Id!=null&&Confirm(I18n.Get("End FTP release?", "2affe725f40f")))await engine.StopFtpShare(new(view.Id,true),lifetime.Token);});
        access.Click+=(_,_)=>Safe(Access);accept.Click+=(_,_)=>Approve(true);reject.Click+=(_,_)=>Approve(false);
        receive.CheckedChanged+=(_,_)=>RefreshView();
        Adapters();RenderFiles();
        if(endpoint!=null)
        {
            for(int i=0;i<adapters.Items.Count;i++)
                if(adapters.Items[i] is AdapterChoice choice&&choice.Adapter.Id==endpoint.AdapterId&&choice.Adapter.Address==endpoint.Adapter){adapters.SelectedIndex=i;break;}
            peer.Text=endpoint.Peer;
        }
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
    private static void Row(TableLayoutPanel grid,int row,string title,Control value)
    {grid.Controls.Add(new Label{Text=title,AutoSize=true,Anchor=AnchorStyles.Left},0,row);grid.Controls.Add(value,1,row);}
    private static TableLayoutPanel WithButtons(Control value,params Button[] buttons)
    {
        var grid=new TableLayoutPanel{Dock=DockStyle.Fill,AutoSize=true,ColumnCount=buttons.Length+1};
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));grid.Controls.Add(value,0,0);
        for(int i=0;i<buttons.Length;i++){grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));grid.Controls.Add(buttons[i],i+1,0);}return grid;
    }
    private Button Button(string text,Action command)
    {var button=MainWindow.Button(text);button.Click+=(_,_)=>Safe(command);return button;}
    private bool Confirm(string question)=>!LocalUsers.Locked&&!LocalSessionGuard.Covered&&
        MessageBox.Show(this,question,"FTP share",MessageBoxButtons.YesNo,MessageBoxIcon.Question)==DialogResult.Yes;
    private void Safe(Action command)
    {
        if(LocalUsers.Locked||LocalSessionGuard.Covered)return;
        try{command();}catch(Exception error)when(error is not OutOfMemoryException){MessageBox.Show(this,I18n.Display(error.Message),I18n.Get("FTP share", "e3e52523a9e8"));}
    }
    private async Task Run(Func<Task> command)
    {
        if(busy||LocalUsers.Locked||LocalSessionGuard.Covered)return;busy=true;RefreshView();
        try{await command();}catch(OperationCanceledException){}
        catch(Exception error)when(error is not OutOfMemoryException){if(!IsDisposed)MessageBox.Show(this,I18n.Display(error.Message),I18n.Get("FTP share", "e3e52523a9e8"));}
        finally{busy=false;if(!IsDisposed)RefreshView();}
    }
    private void Adapters()
    {
        var old=(adapters.SelectedItem as AdapterChoice)?.Adapter;adapters.Items.Clear();
        foreach(var link in Engine.DeviceLinkAdapters())adapters.Items.Add(new AdapterChoice(link));
        if(adapters.Items.Count>0)adapters.SelectedIndex=0;
        if(old!=null)for(int i=0;i<adapters.Items.Count;i++)if(adapters.Items[i] is AdapterChoice choice&&choice.Adapter.Id==old.Id&&choice.Adapter.Address==old.Address)
            {adapters.SelectedIndex=i;break;}
    }
    private void ChooseDirectory()
    {using var dialog=new FolderBrowserDialog{SelectedPath=directory.Text};if(dialog.ShowDialog(this)==DialogResult.OK)directory.Text=dialog.SelectedPath;}
    private void RenderFiles()
    {
        files.Items.Clear();var jobs=engine.Snapshot().Jobs;
        foreach(var id in items)files.Items.Add(new Selection(id,0,Path.GetFileName(jobs.FirstOrDefault(job=>job.Id==id)?.File??id)));
        foreach(var path in paths)files.Items.Add(new Selection(path,1,Path.GetFileName(path)));
        foreach(var folder in folders)files.Items.Add(new Selection(folder,2,folder));
    }
    private void ChooseFiles()
    {
        using var dialog=new OpenFileDialog{Multiselect=true};if(dialog.ShowDialog(this)!=DialogResult.OK)return;
        foreach(var path in dialog.FileNames)if(items.Count+paths.Count+folders.Count<32&&!paths.Contains(path,StringComparer.OrdinalIgnoreCase))paths.Add(path);
        RenderFiles();
    }
    private void ChooseFolder()
    {
        using var dialog=new FolderBrowserDialog();
        if(dialog.ShowDialog(this)==DialogResult.OK&&items.Count+paths.Count+folders.Count<32&&!folders.Contains(dialog.SelectedPath))folders.Add(dialog.SelectedPath);
        RenderFiles();
    }
    private void Remove()
    {
        foreach(var value in files.SelectedItems.Cast<Selection>().ToArray())
            if(value.Kind==0)items.Remove(value.Value);else if(value.Kind==1)paths.Remove(value.Value);else folders.Remove(value.Value);
        RenderFiles();
    }
    private async Task Start()
    {
        var adapter=(adapters.SelectedItem as AdapterChoice)?.Adapter??throw new FormatException(I18n.Get("Select a local adapter.", "acd80439d2b0"));
        var mode=(ModeChoice)modes.SelectedItem!;
        var request=new FtpShareRequest(adapter.Address,peer.Text,items.ToArray(),paths.ToArray(),folders.ToArray(),receive.Checked?directory.Text:null,
            (int)port.Value,(int)minutes.Value,(long)maximum.Value*1048576,mode.Id,adapter.Id,Discovery:discovery.Checked,AllowActive:activeMode.Checked,
            AllowAtomicUploads:atomicUploads.Checked,PackageUploads:receive.Checked&&packages.Checked);
        var review=engine.PreviewFtpShare(request);
        string question=review.Entries.Count(item=>!item.Directory)+(" " + I18n.Get("Files for:", "830e0022f8bd") + " ")+review.Peer+" freigeben"+
            (review.Receive?(" " + I18n.Get("and received confirmed uploads?", "fdabee2d355b")):"?");
        if(mode.Id=="plain")question+=("\r\n" + I18n.Get("FTP transmits access data and files unencrypted.", "6c06ea41ed75"));
        if(review.AllowActive)question+=("\r\n" + I18n.Get("The confirmed counterpart may specify the active data port (from 1024).", "9d6f849a54a7"));
        if(review.AllowAtomicUploads)question+=("\r\n" + I18n.Get("Compatible clients can confirm the final filename in advance and cache it until the rename.", "aea4f891059c"));
        if(review.PackageUploads)question+=("\r\n" + I18n.Get("Folder packages are prepared and offered together for takeover.", "d44cea3fe72c"));
        if(Confirm(question))await engine.StartFtpShare(request with{Revision=review.Revision,Confirm=true},lifetime.Token);
    }
    private void Access()
    {
        var view=engine.FtpShareCurrent();if(view.Id==null||!Confirm(I18n.Get("Show access data of the active FTP release?", "4c56a7d32ae8")))return;
        var credentials=engine.FtpShareCredentials(new(view.Id,true));
        using var dialog=new Form();ServicesWindow.Style(dialog,"FTP-Freigabezugang",new Size(720,245));
        var grid=Grid(4);grid.Padding=new Padding(10);int row=0;
        foreach(var pair in new[]{(I18n.Get("Address", "79e5cf20de0b"),credentials.Address),(I18n.Get("Username", "fc309e30dbbe"),credentials.User),(I18n.Get("Password", "a36c101570cc"),credentials.Password),("SHA-256",credentials.Fingerprint??"")})
        {
            var value=new TextBox{Text=pair.Item2,ReadOnly=true,Dock=DockStyle.Fill,AccessibleName=pair.Item1};
            Row(grid,row++,pair.Item1,WithButtons(value,Button(I18n.Get("Copy", "472050b730a6"),()=>{if(value.Text.Length>0)Clipboard.SetText(value.Text);})));
        }
        dialog.Controls.Add(grid);dialog.ShowDialog(this);
    }
    private void Approve(bool yes)=>Safe(()=>
    {
        var view=engine.FtpShareCurrent();
        if(view.Id!=null&&view.Offer is {} pending&&
            (yes&&pending.FolderFiles!=null?PrivateFolderTransferDialog.ConfirmOffer(this,"FTP / FTPS",directory.Text,
                new(pending.Id,pending.Revision,pending.File,pending.Bytes??0,pending.Deadline,pending.FolderFiles)):
                Confirm(yes?"Upload "+pending.File+(" " + I18n.Get("accept?", "ce245acc209f")):I18n.Get("Reject the upload?", "781ccbcf8331"))))
            engine.ApproveFtpShare(new(view.Id,pending.Id,pending.Revision,yes,true));
    });
    private void History()
    {
        using var dialog=new Form();ServicesWindow.Style(dialog,I18n.Get("FTP release history", "c55911e125cf"),new Size(850,420));
        var list=new ListView{Dock=DockStyle.Fill,View=View.Details,FullRowSelect=true,AccessibleName=I18n.Get("FTP release history", "c55911e125cf")};
        list.Columns.Add(I18n.Get("Time", "74f24931f4dc"),140);list.Columns.Add(I18n.Get("File", "e9028a569297"),245);list.Columns.Add(I18n.Get("Peer", "6d1e0765218a"),150);list.Columns.Add(I18n.Get("Direction", "73ea47c950ba"),90);list.Columns.Add("Status",145);
        foreach(var item in engine.FtpShareHistory())list.Items.Add(new ListViewItem([item.Finished.ToLocalTime().ToString("g"),item.File?.Name??item.TreeTarget??"",
            item.Peer,item.Direction=="send"?I18n.Get("Send", "079bef4e232f"):I18n.Get("Receiving", "8e6e9ad4d24a"),item.State+(item.Files!=null?" · "+item.Files.Length+(" " + I18n.Get("Files", "09cce161bf4c")):"")]){Tag=item});
        list.DoubleClick+=(_,_)=>
        {
            if(list.SelectedItems.Count==1&&list.SelectedItems[0].Tag is FtpShareReceipt receipt)
                PrivateFolderTransferDialog.Receipt(dialog,receipt.Mode=="plain"?"FTP":"FTPS",receipt.State,receipt.TreeTarget,receipt.Issue,receipt.Staging,
                    receipt.Files??(receipt.File==null?[]:[receipt.File]));
        };
        dialog.Controls.Add(list);dialog.ShowDialog(this);
    }
    internal static string Describe(FtpShareStatus view)=>view.State=="active"?view.Files+(" " + I18n.Get("Files ·", "ecc4b8a1c48d") + " ")+view.Connected+(" " + I18n.Get("Connections ·", "6588738a02ec") + " ")+view.Uploads+" Uploads"+
        (view.PendingPublications>0?" · "+view.PendingPublications+(" " + I18n.Get("Waiting for publication", "f10f07601b4a")):"")+
        ((view.Packages?.Length??0)>0?" · "+view.Packages!.Length+(" " + I18n.Get("Prepared folders", "36773bb3f6df")):""):view.Issue??"Ready";
    private void RefreshView()
    {
        if(IsDisposed||LocalUsers.Locked||LocalSessionGuard.Covered)return;
        try
        {
            var view=engine.FtpShareCurrent();bool active=view.State=="active";
            address.Text=view.Address??"";fingerprint.Text=view.Fingerprint??"";
            accept.Text=view.Offer?.FolderFiles!=null?I18n.Get("Accept folders …", "ecb908207156"):I18n.Get("Accept upload …", "77fd6564a4c3");
            offer.Text=view.Offer is {} pending?pending.File+" · "+(pending.Bytes.HasValue?pending.Bytes.Value.ToString("N0")+" Bytes":
                "bis "+pending.MaximumBytes.ToString("N0")+" Bytes")+
                (pending.FolderFiles!=null?" · "+pending.FolderFiles.Count(item=>!item.Directory)+(" " + I18n.Get("Files", "09cce161bf4c")):"")+" · "+
                Math.Max(0,(int)(pending.Deadline-DateTimeOffset.UtcNow).TotalSeconds)+" s":"";
            status.Text=Describe(view)+PrivateShareWindow.DiscoveryStatus(view.Discovery)+
                (view.DataMode!=null?" · Datenkanal "+(view.DataMode=="active"?"aktiv":"passiv"):"");
            start.Enabled=!active&&!busy;stop.Enabled=access.Enabled=active&&!busy;
            discovery.Enabled=activeMode.Enabled=atomicUploads.Enabled=!active&&!busy;
            packages.Enabled=receive.Checked&&!active&&!busy;
            accept.Enabled=reject.Enabled=view.Offer!=null;
        }
        catch(Exception error)when(error is not OutOfMemoryException){status.Text=I18n.Display(error.Message);}
    }
}
