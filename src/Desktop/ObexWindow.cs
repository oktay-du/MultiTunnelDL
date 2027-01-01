using MultiTunnelDL.Core;

internal sealed class ObexWindow:Form
{
    private readonly Engine engine;
    private readonly List<string> jobs=[],paths=[];
    private readonly TextBox receiver=new(){Width=200,PlaceholderText=I18n.Get("Bluetooth address", "a77fb62442d9"),AccessibleName=I18n.Get("Bluetooth receivers", "c53e9d893108")};
    private readonly TextBox sender=new(){Width=200,PlaceholderText=I18n.Get("Bluetooth address", "a77fb62442d9"),AccessibleName="Bluetooth-Dateisender"};
    private readonly CheckBox sendAuthentication=new(){Text=I18n.Get("Authenticated Bluetooth encryption", "ba0591ded172"),Checked=true,AutoSize=true};
    private readonly CheckBox receiveAuthentication=new(){Text=I18n.Get("Authenticated Bluetooth encryption", "ba0591ded172"),Checked=true,AutoSize=true};
    private readonly TextBox folder=new(){Dock=DockStyle.Fill,ReadOnly=true,AccessibleName=I18n.Get("Bluetooth reception folder", "708be26263d0")};
    private readonly NumericUpDown minutes=new(){Minimum=1,Maximum=120,Value=10,Width=65,AccessibleName=I18n.Get("Reception time in minutes", "0c101cd69665")};
    private readonly NumericUpDown size=new(){Minimum=1,Maximum=4095,Value=1024,Width=80,AccessibleName=I18n.Get("Maximum file size in MiB", "80e962dd9cb8")};
    private readonly ListView files=new(){Dock=DockStyle.Fill,View=View.Details,FullRowSelect=true,MultiSelect=true,AccessibleName=I18n.Get("Bluetooth file selection", "2067fc5307fe")};
    private readonly TextBox offer=new(){Dock=DockStyle.Fill,ReadOnly=true,Multiline=true,AccessibleName="Bluetooth-Dateiangebot"};
    private readonly Label sendStatus=new(){Dock=DockStyle.Fill,UseMnemonic=false,AutoEllipsis=true,AccessibleName=I18n.Get("Bluetooth send status", "52220c37a7a5")};
    private readonly Label receiveStatus=new(){Dock=DockStyle.Fill,UseMnemonic=false,AutoEllipsis=true,AccessibleName=I18n.Get("Bluetooth Reception Status", "b5a9dd935186")};
    private readonly ProgressBar sent=new(){Dock=DockStyle.Fill,Maximum=1000,AccessibleName=I18n.Get("Bluetooth transmission progress", "36909cfcb135")};
    private readonly ProgressBar received=new(){Dock=DockStyle.Fill,Maximum=1000,AccessibleName=I18n.Get("Bluetooth reception progress", "fa98a3ab81c9")};
    private readonly Button start=MainWindow.Button(I18n.Get("Send …", "fcc2a19a906f"),true),stop=MainWindow.Button(I18n.Get("Cancel", "f7ff1178af20")),
        listen=MainWindow.Button(I18n.Get("Open reception …", "246ac4938912"),true),end=MainWindow.Button(I18n.Get("End of reception", "d272240e9dbb")),
        accept=MainWindow.Button(I18n.Get("Acceptance", "3d9ac3f1c8e7"),true),decline=MainWindow.Button(I18n.Get("Decline", "7be75ced7162"));
    private readonly System.Windows.Forms.Timer timer=new(){Interval=300};
    private readonly CancellationTokenSource lifetime=new();
    private string? sendId,receiveId;
    private bool busy,closing,allowClose;
    internal ObexWindow(Engine engine,IEnumerable<string>? selected=null,string? peer=null)
    {
        this.engine=engine;if(selected!=null)jobs.AddRange(selected.Distinct(StringComparer.Ordinal).Take(32));
        if(peer!=null)receiver.Text=sender.Text=peer;
        ServicesWindow.Style(this,"Bluetooth-Dateiaustausch · OBEX",new Size(900,590));MinimumSize=new Size(640,460);
        FormBorderStyle=FormBorderStyle.Sizable;
        var tabs=new TabControl{Dock=DockStyle.Fill,AccessibleName="Bluetooth-Dateiaustausch"};
        var sendPage=new TabPage(I18n.Get("Send", "079bef4e232f"));var receivePage=new TabPage(I18n.Get("Receive", "20f20868a0fe"));tabs.TabPages.AddRange([sendPage,receivePage]);Controls.Add(tabs);
        var sendGrid=Grid(2);var pickReceiver=MainWindow.Button(I18n.Get("Select the device …", "755034a2cd60"));
        ServicesWindow.Row(sendGrid,I18n.Get("Recipient", "2f3ce594bc51"),Bar(receiver,pickReceiver),0);ServicesWindow.Row(sendGrid,I18n.Get("Connection", "036781f17340"),sendAuthentication,1);
        var sendActions=Bar(Button(I18n.Get("Add files …", "a71730265cd2"),AddFiles),Button(I18n.Get("From download history …", "2d5c6a747ac5"),AddJobs),Button(I18n.Get("Remove selected", "6cf3c2bfc54c"),Remove),
            start,stop,Button(I18n.Get("History …", "5fb2f7b7bbf3"),History));sendActions.Dock=DockStyle.Top;
        files.Columns.Add(I18n.Get("File", "e9028a569297"),520);files.Columns.Add(I18n.Get("Size", "aedc3f80989a"),150);
        var sendBottom=Grid(2);sendBottom.Dock=DockStyle.Bottom;
        ServicesWindow.Row(sendBottom,I18n.Get("Progress", "abfc3f29bb60"),sent,0);ServicesWindow.Row(sendBottom,"Status",sendStatus,1);
        sendPage.Controls.AddRange([files,sendBottom,sendActions,sendGrid]);
        var receiveGrid=Grid(4);var pickSender=MainWindow.Button(I18n.Get("Select the device …", "755034a2cd60"));
        ServicesWindow.Row(receiveGrid,I18n.Get("Channel", "c299f9b85cb2"),Bar(sender,pickSender),0);
        var destination=new TableLayoutPanel{Dock=DockStyle.Fill,AutoSize=true,ColumnCount=2};
        destination.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));destination.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        destination.Controls.Add(folder,0,0);destination.Controls.Add(Button(I18n.Get("Folder …", "779b440cbf2e"),ChooseFolder),1,0);
        ServicesWindow.Row(receiveGrid,I18n.Get("Receiving folders", "9840d0dec9d2"),destination,1);
        ServicesWindow.Row(receiveGrid,I18n.Get("Receiving", "8e6e9ad4d24a"),Bar(minutes,new Label{Text=I18n.Get("Minutes", "135cc4d303fb"),AutoSize=true},size,new Label{Text=I18n.Get("MiB per file", "58c0c398c942"),AutoSize=true}),2);
        ServicesWindow.Row(receiveGrid,I18n.Get("Connection", "036781f17340"),receiveAuthentication,3);
        var receiveActions=Bar(listen,end,accept,decline,Button(I18n.Get("History …", "5fb2f7b7bbf3"),History));receiveActions.Dock=DockStyle.Top;
        var receiveBottom=Grid(2);receiveBottom.Dock=DockStyle.Bottom;
        ServicesWindow.Row(receiveBottom,I18n.Get("Progress", "abfc3f29bb60"),received,0);ServicesWindow.Row(receiveBottom,"Status",receiveStatus,1);
        receivePage.Controls.AddRange([offer,receiveBottom,receiveActions,receiveGrid]);
        pickReceiver.Click+=async (_,_)=>await Run(async ()=>
        {if(await WindowsDeviceList.PickBluetooth(engine,this,lifetime.Token) is {} address)receiver.Text=address;});
        pickSender.Click+=async (_,_)=>await Run(async ()=>
        {if(await WindowsDeviceList.PickBluetooth(engine,this,lifetime.Token) is {} address)sender.Text=address;});
        start.Click+=(_,_)=>Safe(Start);stop.Click+=(_,_)=>Safe(()=>{if(sendId!=null)engine.StopObex(new(sendId,true));});
        listen.Click+=async (_,_)=>await Run(StartReceive);end.Click+=async (_,_)=>await Run(StopReceive);
        accept.Click+=(_,_)=>Safe(()=>Decide(true));decline.Click+=(_,_)=>Safe(()=>Decide(false));
        Render();timer.Tick+=(_,_)=>RefreshStatus();timer.Start();RefreshStatus();
        FormClosing+=async (_,e)=>
        {
            if(allowClose)return;e.Cancel=true;if(closing)return;closing=true;timer.Stop();lifetime.Cancel();
            if(sendId!=null)engine.StopObex(new(sendId,true));while(busy)await Task.Delay(50);
            try{await StopReceive();}catch(Exception error)when(error is not OutOfMemoryException){}
            allowClose=true;if(!IsDisposed)Close();
        };
        FormClosed+=(_,_)=>{timer.Dispose();lifetime.Dispose();};
    }
    private static TableLayoutPanel Grid(int rows)
    {
        var grid=new TableLayoutPanel{ColumnCount=2,RowCount=rows,AutoSize=true,Dock=DockStyle.Top,Padding=new Padding(8)};
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,140));grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));return grid;
    }
    private static FlowLayoutPanel Bar(params Control[] controls)
    {var bar=new FlowLayoutPanel{Dock=DockStyle.Fill,AutoSize=true,WrapContents=true};bar.Controls.AddRange(controls);return bar;}
    private Button Button(string text,Action action)
    {var button=MainWindow.Button(text);button.Click+=(_,_)=>Safe(action);return button;}
    private void Safe(Action action)
    {
        if(closing || LocalSessionGuard.Covered || LocalUsers.Locked)return;
        try{action();}catch(Exception error)when(error is not OutOfMemoryException){MessageBox.Show(this,I18n.Display(error.Message),"Bluetooth",MessageBoxButtons.OK,MessageBoxIcon.Information);}
    }
    private async Task Run(Func<Task> action)
    {
        if(busy || closing || LocalSessionGuard.Covered || LocalUsers.Locked)return;
        busy=true;try{await action();}
        catch(Exception error)when(error is not OutOfMemoryException)
        {if(!closing)MessageBox.Show(this,I18n.Display(error.Message),"Bluetooth",MessageBoxButtons.OK,MessageBoxIcon.Information);}
        finally{busy=false;if(!closing)RefreshStatus();}
    }
    private void Render()
    {
        files.Items.Clear();
        foreach(string path in paths)
            files.Items.Add(new ListViewItem([Path.GetFileName(path),File.Exists(path)?TheaterMediaOptionsWindow.Bytes(new FileInfo(path).Length):""]){Tag=path});
        var snapshot=engine.Snapshot().Jobs;
        foreach(string id in jobs)
        {
            var item=snapshot.FirstOrDefault(job=>job.Id==id);
            files.Items.Add(new ListViewItem([item==null?id:Path.GetFileName(item.File),item==null?"":TheaterMediaOptionsWindow.Bytes(item.Bytes)]){Tag=id});
        }
    }
    private void AddFiles()
    {
        using var chooser=new OpenFileDialog{Multiselect=true};
        if(chooser.ShowDialog(this)==DialogResult.OK)
            foreach(string file in chooser.FileNames)
            {
                if(paths.Count+jobs.Count>=32)break;if(!paths.Contains(file,StringComparer.OrdinalIgnoreCase))paths.Add(file);
            }
        Render();
    }
    private void AddJobs()
    {
        using var dialog=new Form();ServicesWindow.Style(dialog,I18n.Get("Ready downloads", "acd8b0003f39"),new Size(740,430));
        var list=new ListView{Dock=DockStyle.Fill,View=View.Details,CheckBoxes=true,AccessibleName=I18n.Get("Ready downloads", "acd8b0003f39")};
        list.Columns.Add(I18n.Get("File", "e9028a569297"),480);list.Columns.Add(I18n.Get("Size", "aedc3f80989a"),150);
        foreach(var job in engine.Snapshot().Jobs.Where(item=>item.Status=="Finished" && File.Exists(item.File)).Take(2000))
            list.Items.Add(new ListViewItem([Path.GetFileName(job.File),TheaterMediaOptionsWindow.Bytes(job.Bytes)]){Tag=job.Id,Checked=jobs.Contains(job.Id)});
        var apply=MainWindow.Button(I18n.Get("Apply", "936378b371b9"),true);apply.Dock=DockStyle.Bottom;apply.DialogResult=DialogResult.OK;
        dialog.Controls.AddRange([list,apply]);dialog.AcceptButton=apply;
        if(dialog.ShowDialog(this)==DialogResult.OK){jobs.Clear();jobs.AddRange(list.CheckedItems.Cast<ListViewItem>().Select(item=>(string)item.Tag!).Take(32-paths.Count));Render();}
    }
    private void Remove()
    {
        foreach(var item in files.SelectedItems.Cast<ListViewItem>().ToArray())
            if(item.Tag is string value){jobs.Remove(value);paths.Remove(value);}
        Render();
    }
    private void ChooseFolder()
    {
        using var dialog=new FolderBrowserDialog{ShowNewFolderButton=false};
        if(dialog.ShowDialog(this)==DialogResult.OK)folder.Text=dialog.SelectedPath;
    }
    private void Start()
    {
        var request=new ObexSendRequest(receiver.Text.Trim(),jobs.ToArray(),paths.ToArray(),sendAuthentication.Checked);
        var review=engine.PreviewObex(request);
        if(MessageBox.Show(this,$"{review.Files.Length} {I18n.Get("Files submitted to", "6fd8e74c3d3f")} {review.Receiver} Send?\n"+
            string.Join("\n",review.Files.Select(file=>file.Name))+"\n"+
            (review.Authenticated?I18n.Get("Authenticated Bluetooth connection", "137213a956b4"):I18n.Get("Bluetooth connection with optional authentication", "f90d3a253fae")),
            "Bluetooth-Dateiaustausch",MessageBoxButtons.OKCancel,MessageBoxIcon.Question)!=DialogResult.OK)return;
        sendId=engine.StartObex(request with{Revision=review.Revision,Confirm=true}).Id;RefreshStatus();
    }
    private async Task StartReceive()
    {
        var request=new ObexReceiveRequest(sender.Text.Trim(),folder.Text,(int)minutes.Value,(long)size.Value*1024*1024,receiveAuthentication.Checked);
        var review=engine.PreviewObexReceive(request);
        if(MessageBox.Show(this,$"{I18n.Get("Bluetooth files of", "8047ae5a5c36")} {review.Sender} {I18n.Get("For", "cd23c4c603b3")} {review.Minutes} Received minutes?\n"+
            I18n.Get("Each file is displayed individually for acceptance.", "e13588834b52"),"Bluetooth",MessageBoxButtons.OKCancel,MessageBoxIcon.Question)!=DialogResult.OK)return;
        receiveId=(await engine.StartObexReceive(request with{Revision=review.Revision,Confirm=true},lifetime.Token)).Id;
    }
    private async Task StopReceive()
    {if(receiveId is {} active){await engine.StopObexReceive(new(active,true),CancellationToken.None);receiveId=null;}}
    private void Decide(bool approved)
    {
        var view=engine.ObexReceiveCurrent();if(view.Id!=receiveId || view.Offer is not {} item)return;
        engine.ApproveObexReceive(new(view.Id!,item.Id,item.Revision,approved,true));
    }
    internal static string Describe(ObexSendStatus view)=>view.Issue??(view.State switch
    {"connecting"=>I18n.Get("Connecting Bluetooth device …", "b77bfdb36948"),"awaiting-receiver"=>I18n.Get("Wait for File Acceptance", "e28ad8652252"),"sending"=>(I18n.Get("Send ·", "47d2c0335843") + " ")+view.File,
        "sent"=>I18n.Get("Transfer confirmed", "b008a60c8d08"),"partial"=>I18n.Get("Partial transfer", "a1a1f765da76"),"rejected"=>I18n.Get("Rejected file", "6f3a77006ef0"),"cancelled"=>I18n.Get("Transfer ended", "56e7fb8db691"),_=>"Ready"});
    internal static string Describe(ObexReceiveStatus view)=>view.Issue??(view.State switch
    {"listening"=>I18n.Get("Bluetooth file reception open", "4f5d6f367e12"),"connecting"=>I18n.Get("Bluetooth connection is being established …", "d3d9b4b7803c"),"approval"=>I18n.Get("File offer awaits acceptance", "1989424ed101"),
        "receiving"=>TheaterMediaOptionsWindow.Bytes(view.Received)+" empfangen","closed"=>I18n.Get("Reception ended", "57eaa9f1c8b6"),_=>"Ready"});
    private void RefreshStatus()
    {
        if(closing || IsDisposed)return;if(LocalSessionGuard.Covered || LocalUsers.Locked){Close();return;}
        try
        {
            var outgoing=engine.ObexCurrent();bool sending=outgoing.State is "connecting" or "awaiting-receiver" or "sending";
            start.Enabled=!busy && !sending;stop.Enabled=sending && outgoing.Id==sendId;sendStatus.Text=Describe(outgoing);
            sent.Value=outgoing.TotalBytes>0?(int)Math.Clamp(outgoing.Bytes*1000d/outgoing.TotalBytes,0,1000):outgoing.State=="sent"?1000:0;
            var incoming=engine.ObexReceiveCurrent();bool listening=incoming.State is not ("idle" or "closed");
            listen.Enabled=!busy && !listening;end.Enabled=!busy && listening && incoming.Id==receiveId;receiveStatus.Text=Describe(incoming);
            received.Value=incoming.Total is >0?(int)Math.Clamp(incoming.Received*1000d/incoming.Total.Value,0,1000):incoming.Completed>0?1000:0;
            var item=incoming.Id==receiveId?incoming.Offer:null;accept.Enabled=decline.Enabled=item!=null;
            offer.Text=item==null?"":item.Name+"\r\n"+(item.Bytes is long bytes?TheaterMediaOptionsWindow.Bytes(bytes):I18n.Get("File size still unknown", "b8aaca6c4230"))+
                " · "+item.Mime+"\r\n"+item.Sender;
        }
        catch(Exception error)when(error is not OutOfMemoryException){}
    }
    private void History()
    {
        using var dialog=new Form();ServicesWindow.Style(dialog,I18n.Get("Bluetooth file history", "89a0f6e3f2e9"),new Size(800,420));
        var list=new ListView{Dock=DockStyle.Fill,View=View.Details,FullRowSelect=true,AccessibleName=I18n.Get("Bluetooth file history", "89a0f6e3f2e9")};
        list.Columns.Add(I18n.Get("Time", "74f24931f4dc"),155);list.Columns.Add(I18n.Get("Direction", "73ea47c950ba"),90);list.Columns.Add(I18n.Get("Device", "b32db78620d9"),150);list.Columns.Add(I18n.Get("File", "e9028a569297"),220);list.Columns.Add("Status",110);
        foreach(var entry in engine.ObexHistory())
            foreach(var file in entry.Files)
                list.Items.Add(new ListViewItem([entry.Finished.ToLocalTime().ToString("g"),entry.Direction=="send"?I18n.Get("Send", "079bef4e232f"):I18n.Get("Receiving", "8e6e9ad4d24a"),
                    entry.Peer,file.Name,file.State]));
        dialog.Controls.Add(list);dialog.ShowDialog(this);
    }
}
