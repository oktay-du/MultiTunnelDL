using MultiTunnelDL.Core;

internal sealed class HuaweiShareWindow:Form
{
    private sealed record AdapterChoice(LocalLinkAdapter Value)
    {public override string ToString()=>Value.Name+" · "+Value.Address;}
    private sealed record FileChoice(string? Id,string? Path,string Name,long Length);
    private readonly Engine engine;
    private readonly List<FileChoice> files=[];
    private readonly ComboBox adapters=new(){DropDownStyle=ComboBoxStyle.DropDownList,Width=290,AccessibleName="Huawei-Share-Netzwerkadapter"};
    private readonly TextBox receiver=new(){Width=145,PlaceholderText=I18n.Get("Recipient IP", "f5dfe7534c72"),AccessibleName=I18n.Get("Huawei share recipients", "e86da2e71925")};
    private readonly NumericUpDown port=new(){Minimum=1,Maximum=65535,Value=38790,Width=80,AccessibleName=I18n.Get("Announced device port", "27c6d529d30a")};
    private readonly TextBox name=new(){Width=160,MaxLength=60,Text="MultiTunnelDL",AccessibleName=I18n.Get("Own device name", "dac1716101db")};
    private readonly TextBox fingerprint=new(){Width=450,MaxLength=95,PlaceholderText=I18n.Get("Optional known SHA-256 device key", "3b185ab5d5de"),
        AccessibleName=I18n.Get("Known SHA-256 device key", "cf78594f351a")};
    private readonly ListView list=new(){Dock=DockStyle.Fill,View=View.Details,FullRowSelect=true,MultiSelect=true,AccessibleName=I18n.Get("Files for Huawei Share", "da73e9ecc725")};
    private readonly Label status=new(){Dock=DockStyle.Fill,AutoEllipsis=true,UseMnemonic=false,AccessibleName="Huawei-Share-Status"};
    private readonly TextBox observed=new(){Dock=DockStyle.Fill,ReadOnly=true,AccessibleName=I18n.Get("Reported SHA-256 device key", "c7959bf2c9d0")};
    private readonly ProgressBar progress=new(){Dock=DockStyle.Fill,Maximum=1000,AccessibleName=I18n.Get("Huawei share progress", "50e10a028b4a")};
    private readonly Button start=MainWindow.Button(I18n.Get("Send …", "fcc2a19a906f"),true),stop=MainWindow.Button(I18n.Get("Cancel", "f7ff1178af20")),
        approve=MainWindow.Button(I18n.Get("Confirming device keys", "2b7546c55c52")),history=MainWindow.Button(I18n.Get("History …", "5fb2f7b7bbf3"));
    private readonly System.Windows.Forms.Timer timer=new(){Interval=300};
    private readonly List<Control> editing=[];

    internal HuaweiShareWindow(Engine engine,IEnumerable<string>? ids=null,WindowsDirectEndpoint? endpoint=null,int? peerPort=null)
    {
        this.engine=engine;
        ServicesWindow.Style(this,"Huawei Share",new Size(990,590));
        MinimumSize=new Size(650,450);
        FormBorderStyle=FormBorderStyle.Sizable;
        var root=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=1,RowCount=5,Padding=new Padding(10)};
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.Percent,100));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        var refresh=MainWindow.Button(I18n.Get("Update the adapter", "fab154cbfe29"));
        refresh.Click+=(_,_)=>Safe(()=>RefreshAdapters(null));
        root.Controls.Add(Bar(adapters,refresh,receiver,port,name),0,0);
        root.Controls.Add(Bar(fingerprint),0,1);
        list.Columns.Add(I18n.Get("File name", "9b5378efc9fc"),410);list.Columns.Add(I18n.Get("Size", "aedc3f80989a"),140);list.Columns.Add(I18n.Get("Origin", "514fce97d257"),180);
        root.Controls.Add(list,0,2);
        Button add=MainWindow.Button(I18n.Get("Add files …", "a71730265cd2")),jobs=MainWindow.Button(I18n.Get("Download history …", "63ccf3c0fda0")),remove=MainWindow.Button(I18n.Get("Remove", "3828375a2d45"));
        add.Click+=(_,_)=>Safe(AddFiles);jobs.Click+=(_,_)=>Safe(ChooseJobs);
        remove.Click+=(_,_)=>Safe(()=>
        {
            foreach(var row in list.SelectedItems.Cast<ListViewItem>().ToArray())
                if(row.Tag is FileChoice item)files.Remove(item);
            Render();
        });
        root.Controls.Add(Bar(add,jobs,remove,start,stop,history),0,3);
        var bottom=new TableLayoutPanel{Dock=DockStyle.Fill,AutoSize=true,ColumnCount=2,RowCount=3};
        bottom.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));bottom.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        bottom.Controls.Add(progress,0,0);bottom.SetColumnSpan(progress,2);
        bottom.Controls.Add(observed,0,1);bottom.Controls.Add(approve,1,1);
        bottom.Controls.Add(status,0,2);bottom.SetColumnSpan(status,2);
        root.Controls.Add(bottom,0,4);
        Controls.Add(root);
        editing.AddRange([adapters,refresh,receiver,port,name,fingerprint,add,jobs,remove]);
        start.Click+=(_,_)=>Safe(Start);
        stop.Click+=(_,_)=>Safe(()=>
        {
            var current=engine.HuaweiShareCurrent();
            if(current.Id!=null)engine.StopHuaweiShare(new(current.Id,true));
        });
        approve.Click+=(_,_)=>Safe(Approve);
        history.Click+=(_,_)=>Safe(History);
        RefreshAdapters(endpoint);
        if(endpoint!=null)receiver.Text=endpoint.Peer;
        if(peerPort is >=1 and <=65535)port.Value=peerPort.Value;
        AddJobs(ids??[]);Render();
        timer.Tick+=(_,_)=>RefreshStatus();timer.Start();
        FormClosed+=(_,_)=>{timer.Stop();timer.Dispose();};
        RefreshStatus();
    }
    private static FlowLayoutPanel Bar(params Control[] controls)
    {
        var row=new FlowLayoutPanel{Dock=DockStyle.Fill,AutoSize=true,WrapContents=true};
        row.Controls.AddRange(controls);
        return row;
    }
    private void Safe(Action operation)
    {
        if(LocalSessionGuard.Covered||LocalUsers.Locked)return;
        try{operation();}
        catch(Exception error)when(error is not OutOfMemoryException)
        {MessageBox.Show(this,I18n.Display(error.Message),"Huawei Share",MessageBoxButtons.OK,MessageBoxIcon.Information);}
        RefreshStatus();
    }
    private void RefreshAdapters(WindowsDirectEndpoint? endpoint)
    {
        var current=(adapters.SelectedItem as AdapterChoice)?.Value;
        adapters.Items.Clear();
        foreach(var adapter in Engine.DeviceLinkAdapters().Where(item=>!item.Address.Contains(':')))
            adapters.Items.Add(new AdapterChoice(adapter));
        if(adapters.Items.Count>0)adapters.SelectedIndex=0;
        for(int index=0;index<adapters.Items.Count;index++)
            if(adapters.Items[index] is AdapterChoice choice&&choice.Value.Id==(endpoint?.AdapterId??current?.Id)&&
                choice.Value.Address==(endpoint?.Adapter??current?.Address))
                {adapters.SelectedIndex=index;break;}
    }
    private void AddFiles()
    {
        using var dialog=new OpenFileDialog{CheckFileExists=true,Multiselect=true,RestoreDirectory=true};
        if(dialog.ShowDialog(this)!=DialogResult.OK)return;
        foreach(string path in dialog.FileNames)
        {
            if(files.Count>=32)break;
            using var source=LocalShareFiles.Open(path);
            if(!files.Any(item=>string.Equals(item.Path,source.Name,StringComparison.OrdinalIgnoreCase)))
                files.Add(new(null,source.Name,Path.GetFileName(source.Name),source.Length));
        }
        Render();
    }
    private void AddJobs(IEnumerable<string> ids)
    {
        var jobs=engine.Snapshot().Jobs;
        foreach(string id in ids)
        {
            if(files.Count>=32)break;
            var job=jobs.FirstOrDefault(item=>item.Id==id&&item.Status=="Finished");
            if(job==null||!File.Exists(job.File)||files.Any(item=>item.Id==id))continue;
            using var source=LocalShareFiles.Open(job.File);
            files.Add(new(id,null,Path.GetFileName(source.Name),source.Length));
        }
    }
    private void ChooseJobs()
    {
        using var dialog=new Form();ServicesWindow.Style(dialog,I18n.Get("Ready downloads", "acd8b0003f39"),new Size(660,460));
        var entries=new ListView{Dock=DockStyle.Fill,CheckBoxes=true,View=View.Details,AccessibleName=I18n.Get("Select finished downloads", "e88a3baa9b14")};
        entries.Columns.Add(I18n.Get("File name", "9b5378efc9fc"),440);entries.Columns.Add(I18n.Get("Size", "aedc3f80989a"),130);
        foreach(var job in engine.Snapshot().Jobs.Where(item=>item.Status=="Finished"&&File.Exists(item.File)).Take(2000))
            entries.Items.Add(new ListViewItem([Path.GetFileName(job.File),TheaterMediaOptionsWindow.Bytes(job.Bytes)]){Tag=job.Id});
        var apply=MainWindow.Button(I18n.Get("Apply", "936378b371b9"),true);apply.Dock=DockStyle.Bottom;apply.DialogResult=DialogResult.OK;
        dialog.Controls.AddRange([entries,apply]);dialog.AcceptButton=apply;
        if(dialog.ShowDialog(this)==DialogResult.OK)AddJobs(entries.CheckedItems.Cast<ListViewItem>().Select(item=>(string)item.Tag!));
        Render();
    }
    private void Render()
    {
        list.Items.Clear();
        foreach(var item in files)
            list.Items.Add(new ListViewItem([item.Name,TheaterMediaOptionsWindow.Bytes(item.Length),item.Id==null?I18n.Get("Local file", "1f4c4343d60b"):I18n.Get("Download history", "5b1d5fe428af")]){Tag=item});
    }
    private void Start()
    {
        if(adapters.SelectedItem is not AdapterChoice choice)throw new FormatException(I18n.Get("Select a local IPv4 adapter.", "9409647572ca"));
        var request=new HuaweiShareRequest(choice.Value.Address,receiver.Text.Trim(),(int)port.Value,
            files.Where(item=>item.Id!=null).Select(item=>item.Id!).ToArray(),files.Where(item=>item.Path!=null).Select(item=>item.Path!).ToArray(),
            name.Text,fingerprint.Text,choice.Value.Id);
        var review=engine.PreviewHuaweiShare(request);
        string message=review.Files.Length+(" " + I18n.Get("Files ·", "ecc4b8a1c48d") + " ")+TheaterMediaOptionsWindow.Bytes(review.Bytes)+"\n"+
            review.Receiver+":"+review.Port+"\n\n"+string.Join("\n",review.Files.Select(item=>item.Name));
        if(MessageBox.Show(this,message,"Confirm file sharing",MessageBoxButtons.YesNo,MessageBoxIcon.Question,
            MessageBoxDefaultButton.Button2)==DialogResult.Yes)
            engine.StartHuaweiShare(request with{Revision=review.Revision,Confirm=true});
    }
    private void Approve()
    {
        var current=engine.HuaweiShareCurrent();
        if(current.Id==null||current.Fingerprint==null||current.State!="awaiting-key")return;
        if(MessageBox.Show(this,(I18n.Get("Device", "b32db78620d9") + " ")+current.Peer+(" " + I18n.Get("Report the following SHA-256 key:", "8b15e691e99e") + "\n\n")+current.Fingerprint+
            ("\n\n" + I18n.Get("Confirm this key for this transfer after you have checked the correct receiver device.", "50105167f024")),
            "Huawei device key",MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)==DialogResult.Yes)
            engine.ConfirmHuaweiShareKey(new(current.Id,current.Fingerprint,true));
    }
    internal static bool Active(string state)=>state is "preparing" or "connecting" or "awaiting-key" or "awaiting-recipient" or "negotiating" or "sending";
    internal static string Describe(HuaweiShareStatus current)=>current.State switch
    {
        "preparing"=>I18n.Get("Checking files", "e46402077c6f"), "connecting"=>I18n.Get("Connecting equipment", "ec29e875bbde"), "awaiting-key"=>I18n.Get("Confirming device keys", "2b7546c55c52"),
        "awaiting-recipient"=>I18n.Get("Waiting for recipients", "c3bf61cda911"), "negotiating"=>I18n.Get("Prepare file channel", "3eb826af29ea"),
        "sending"=>(I18n.Get("Send ·", "8f8ea99afda6") + " ")+current.Completed+"/"+current.Total, "acknowledged"=>I18n.Get("Recipient has confirmed files", "2552785072c0"),
        "partial"=>I18n.Get("Partial transfer", "a1a1f765da76"), "cancelled"=>"Canceled", "failed"=>I18n.Get("Transfer failed", "baf43a7c2313"),_=>"Ready"
    };
    private void RefreshStatus()
    {
        if(IsDisposed||LocalUsers.Locked||LocalSessionGuard.Covered)return;
        var current=engine.HuaweiShareCurrent();
        bool active=Active(current.State);
        foreach(var element in editing)element.Enabled=!active;
        start.Enabled=!active&&files.Count>0;stop.Enabled=active;approve.Enabled=current.State=="awaiting-key";
        observed.Text=current.Fingerprint??"";
        progress.Value=current.TotalBytes>0?(int)Math.Clamp((double)current.Bytes/current.TotalBytes*1000,0,1000):0;
        status.Text=Describe(current)+(current.Peer==null?"":" · "+current.Peer)+
            (current.Issue==null?"":" · "+current.Issue);
    }
    private void History()
    {
        using var dialog=new Form();ServicesWindow.Style(dialog,I18n.Get("Huawei Share · History", "0c723ba7f34d"),new Size(850,460));
        var rows=new ListView{Dock=DockStyle.Fill,View=View.Details,FullRowSelect=true,AccessibleName=I18n.Get("Huawei share history", "efaad177b459")};
        rows.Columns.Add(I18n.Get("Time", "74f24931f4dc"),140);rows.Columns.Add(I18n.Get("Device", "b32db78620d9"),150);rows.Columns.Add("Status",190);rows.Columns.Add(I18n.Get("Files", "09cce161bf4c"),300);
        foreach(var item in engine.HuaweiShareHistory())
            rows.Items.Add(new ListViewItem([item.Finished.LocalDateTime.ToString("g"),item.Peer,
                item.Direction=="receive"?HuaweiReceiveWindow.Describe(new(State:item.State)):Describe(new(State:item.State)),
                string.Join(" · ",item.Files.Select(file=>file.Name))]));
        var close=MainWindow.Button(I18n.Get("Close", "b808f6e97075"));close.Dock=DockStyle.Bottom;close.DialogResult=DialogResult.Cancel;
        dialog.Controls.AddRange([rows,close]);dialog.CancelButton=close;dialog.ShowDialog(this);
    }
}
