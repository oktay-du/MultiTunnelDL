using MultiTunnelDL.Core;

internal sealed class XiaomiLyraWindow:Form
{
    private sealed record AdapterChoice(LocalLinkAdapter Value)
    {public override string ToString()=>Value.Name+" · "+Value.Address;}
    private sealed record FileChoice(string? Id,string? Path,string Name,long Bytes);
    private readonly Engine engine;
    private readonly List<FileChoice> files=[];
    private readonly ComboBox adapters=new(){DropDownStyle=ComboBoxStyle.DropDownList,Width=280,AccessibleName="Xiaomi-Lyra-Adapter"};
    private readonly TextBox peer=new(){Width=145,PlaceholderText=I18n.Get("Xiaomi device IP", "d039abdb52bc"),AccessibleName=I18n.Get("Xiaomi Lyra device", "a0ce05db6664")};
    private readonly NumericUpDown port=new(){Minimum=0,Maximum=65535,Width=80,AccessibleName=I18n.Get("Announced Lyra device port", "9ce1e6a10f95")};
    private readonly TextBox name=new(){Width=165,MaxLength=60,Text="MultiTunnelDL",AccessibleName=I18n.Get("Own device name", "dac1716101db")};
    private readonly NumericUpDown lanes=new(){Minimum=1,Maximum=8,Value=4,Width=65,AccessibleName=I18n.Get("Parallel Lyra file channels", "b6e1b89be6b7")};
    private readonly NumericUpDown minutes=new(){Minimum=1,Maximum=120,Value=10,Width=65,AccessibleName=I18n.Get("Reception time in minutes", "0c101cd69665")};
    private readonly NumericUpDown maximum=new(){Minimum=1,Maximum=131072,Value=1024,Width=100,AccessibleName=I18n.Get("Maximum reception size in MiB", "a5d196c69525")};
    private readonly TextBox directory=new(){Dock=DockStyle.Fill,ReadOnly=true,AccessibleName=I18n.Get("Lyra reception folder", "abe861aa8c1e")};
    private readonly Label sendIdentity=new(){Dock=DockStyle.Fill,AutoEllipsis=true,UseMnemonic=false,AccessibleName=I18n.Get("Lyra broadcast identity", "c3701f54abd6")};
    private readonly Label receiveIdentity=new(){Dock=DockStyle.Fill,AutoEllipsis=true,UseMnemonic=false,AccessibleName=I18n.Get("Lyra reception identity", "ec46a5f6bf67")};
    private readonly Label status=new(){Dock=DockStyle.Fill,AutoEllipsis=true,UseMnemonic=false,AccessibleName=I18n.Get("Lyra transmission status", "6d703717e00d")};
    private readonly ListView sendFiles=new(){Dock=DockStyle.Fill,View=View.Details,FullRowSelect=true,MultiSelect=true,AccessibleName=I18n.Get("Lyra file selection", "a57b2e2e6a2f")};
    private readonly ListView incomingFiles=new(){Dock=DockStyle.Fill,View=View.Details,FullRowSelect=true,AccessibleName="Lyra-Dateiangebot"};
    private readonly ProgressBar progress=new(){Dock=DockStyle.Fill,Maximum=1000,AccessibleName=I18n.Get("Lyra progress", "336f3df14abf")};
    private readonly Button import=MainWindow.Button(I18n.Get("Importing identity …", "adb07d4bd9ee")),forgetSend=MainWindow.Button(I18n.Get("Remove the sending identity …", "26cda34352f7")),
        forgetReceive=MainWindow.Button(I18n.Get("Remove the receiving identity …", "be0c908ec892")),startSend=MainWindow.Button(I18n.Get("Send …", "fcc2a19a906f"),true),
        startReceive=MainWindow.Button(I18n.Get("Open reception …", "246ac4938912"),true),stop=MainWindow.Button(I18n.Get("Cancel", "f7ff1178af20")),accept=MainWindow.Button(I18n.Get("Assuming …", "4cf9a2578e11"),true),
        reject=MainWindow.Button(I18n.Get("Decline", "7be75ced7162"));
    private readonly List<Control> editing=[];
    private readonly System.Windows.Forms.Timer timer=new(){Interval=300};
    private XiaomiLyraIdentityView sendAccount=new(false),receiveAccount=new(false);
    private string? currentOffer;

    internal XiaomiLyraWindow(Engine engine,IEnumerable<string>? ids=null,WindowsDirectEndpoint? endpoint=null,int? peerPort=null)
    {
        this.engine=engine;
        ServicesWindow.Style(this,"Xiaomi HyperConnect · Lyra",new Size(1030,660));
        MinimumSize=new Size(690,480);
        var root=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=1,RowCount=5,Padding=new Padding(10)};
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.Percent,100));root.RowStyles.Add(new RowStyle(SizeType.AutoSize));root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        var account=new TableLayoutPanel{Dock=DockStyle.Fill,AutoSize=true,ColumnCount=2,RowCount=3};
        account.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));account.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        account.Controls.Add(sendIdentity,0,0);account.Controls.Add(forgetSend,1,0);
        account.Controls.Add(receiveIdentity,0,1);account.Controls.Add(forgetReceive,1,1);
        var login=MainWindow.Button(I18n.Get("Signing up for Xiaomi account …", "2683dd7cff71"),true);
        account.Controls.Add(login,0,2);account.Controls.Add(import,1,2);root.Controls.Add(account,0,0);
        var mirror=MainWindow.Button(I18n.Get("Screen and Apps …", "8ce08db062f2"));
        var clipboard=MainWindow.Button(I18n.Get("Clipboard …", "3ba0a82e2cba"));
        var camera=MainWindow.Button("Telefonkamera …");
        root.Controls.Add(Bar(adapters,peer,port,name,lanes,new Label{Text=I18n.Get("File channels", "ac2d438942d1"),AutoSize=true},mirror,clipboard,camera),0,1);
        var tabs=new TabControl{Dock=DockStyle.Fill,AccessibleName=I18n.Get("Xiaomi Lyra file transfer", "bbfcf020da56")};
        var sending=new TabPage(I18n.Get("Send", "079bef4e232f"));var receiving=new TabPage(I18n.Get("Receive", "20f20868a0fe"));
        tabs.TabPages.AddRange([sending,receiving]);
        Button add=MainWindow.Button(I18n.Get("Add files …", "a71730265cd2")),jobs=MainWindow.Button(I18n.Get("Download history …", "63ccf3c0fda0")),remove=MainWindow.Button(I18n.Get("Remove", "3828375a2d45"));
        var sendActions=Bar(add,jobs,remove,startSend);sendActions.Dock=DockStyle.Top;
        sending.Controls.Add(sendFiles);sending.Controls.Add(sendActions);
        sendFiles.Columns.Add(I18n.Get("File name", "9b5378efc9fc"),420);sendFiles.Columns.Add(I18n.Get("Size", "aedc3f80989a"),140);sendFiles.Columns.Add(I18n.Get("Origin", "514fce97d257"),170);
        var folder=new TableLayoutPanel{Dock=DockStyle.Top,ColumnCount=2,AutoSize=true};
        folder.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));folder.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        var choose=MainWindow.Button(I18n.Get("Receiving folder …", "2d9f2a3fe31c"));
        folder.Controls.Add(directory,0,0);folder.Controls.Add(choose,1,0);
        var receiveActions=Bar(minutes,new Label{Text=I18n.Get("Minutes", "135cc4d303fb"),AutoSize=true},maximum,new Label{Text=I18n.Get("MIB maximum", "eaa7567cc777"),AutoSize=true},startReceive,accept,reject);
        receiveActions.Dock=DockStyle.Top;
        incomingFiles.Columns.Add(I18n.Get("File name", "9b5378efc9fc"),410);incomingFiles.Columns.Add(I18n.Get("Size", "aedc3f80989a"),130);incomingFiles.Columns.Add("SHA-256",240);
        receiving.Controls.Add(incomingFiles);receiving.Controls.Add(receiveActions);receiving.Controls.Add(folder);
        root.Controls.Add(tabs,0,2);root.Controls.Add(progress,0,3);
        var history=MainWindow.Button(I18n.Get("History …", "5fb2f7b7bbf3"));
        var bottom=new TableLayoutPanel{Dock=DockStyle.Fill,AutoSize=true,ColumnCount=2};
        bottom.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));bottom.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        bottom.Controls.Add(status,0,0);bottom.Controls.Add(Bar(stop,history),1,0);root.Controls.Add(bottom,0,4);
        Controls.Add(root);
        editing.AddRange([adapters,peer,port,name,lanes,minutes,maximum,choose,add,jobs,remove,import,forgetSend,forgetReceive,login,mirror,clipboard,camera]);
        foreach(var adapter in Engine.DeviceLinkAdapters().Where(item=>!item.Address.Contains(':')))
            adapters.Items.Add(new AdapterChoice(adapter));
        if(adapters.Items.Count>0)adapters.SelectedIndex=0;
        if(endpoint!=null)
        {
            peer.Text=endpoint.Peer;
            for(int index=0;index<adapters.Items.Count;index++)
                if(adapters.Items[index] is AdapterChoice choice&&choice.Value.Id==endpoint.AdapterId&&choice.Value.Address==endpoint.Adapter)
                {adapters.SelectedIndex=index;break;}
        }
        if(peerPort is >=1 and <=65535)port.Value=peerPort.Value;
        AddJobs(ids??[]);RenderFiles();RefreshIdentities();
        import.Click+=(_,_)=>Safe(Import);
        mirror.Click+=(_,_)=>Safe(()=>
        {
            var chosen=SelectedAdapter().Value;
            using var dialog=new XiaomiMirrorWindow(engine,new(chosen.Address,chosen.Id,peer.Text.Trim()),(int)port.Value);
            dialog.ShowDialog(this);
        });
        clipboard.Click+=(_,_)=>Safe(()=>
        {
            var chosen=SelectedAdapter().Value;
            using var dialog=new XiaomiClipboardWindow(engine,new(chosen.Address,chosen.Id,peer.Text.Trim()),(int)port.Value);
            dialog.ShowDialog(this);
        });
        camera.Click+=(_,_)=>Safe(()=>
        {
            var chosen=SelectedAdapter().Value;
            using var dialog=new XiaomiCameraWindow(engine,new(chosen.Address,chosen.Id,peer.Text.Trim()),(int)port.Value);
            dialog.ShowDialog(this);
        });
        login.Click+=(_,_)=>Safe(()=>{using var dialog=new XiaomiLyraLoginWindow(engine);dialog.ShowDialog(this);RefreshIdentities();});
        forgetSend.Click+=(_,_)=>Safe(()=>Forget(4));forgetReceive.Click+=(_,_)=>Safe(()=>Forget(21));
        add.Click+=(_,_)=>Safe(AddFiles);jobs.Click+=(_,_)=>Safe(ChooseJobs);
        remove.Click+=(_,_)=>Safe(()=>{foreach(var item in sendFiles.SelectedItems.Cast<ListViewItem>().ToArray())
            if(item.Tag is FileChoice value)files.Remove(value);RenderFiles();});
        choose.Click+=(_,_)=>Safe(()=>
        {
            using var picker=new FolderBrowserDialog{Description=I18n.Get("Select the existing receiving folder", "a02ca83207d9"),ShowNewFolderButton=false};
            if(picker.ShowDialog(this)==DialogResult.OK)directory.Text=picker.SelectedPath;
        });
        startSend.Click+=(_,_)=>Safe(StartSend);startReceive.Click+=(_,_)=>Safe(StartReceive);
        accept.Click+=(_,_)=>Safe(()=>Decide(true));reject.Click+=(_,_)=>Safe(()=>Decide(false));
        stop.Click+=(_,_)=>Safe(()=>{var current=engine.XiaomiLyraCurrent();if(current.Id!=null)engine.StopXiaomiLyra(new(current.Id,true));});
        history.Click+=(_,_)=>Safe(History);
        timer.Tick+=(_,_)=>RefreshStatus();timer.Start();
        FormClosed+=(_,_)=>{timer.Stop();timer.Dispose();};
        RefreshStatus();
    }
    private static FlowLayoutPanel Bar(params Control[] controls)
    {
        var content=new FlowLayoutPanel{Dock=DockStyle.Fill,AutoSize=true,WrapContents=true};
        content.Controls.AddRange(controls);return content;
    }
    private void Safe(Action action)
    {
        if(LocalUsers.Locked||LocalSessionGuard.Covered)return;
        try{action();}
        catch(Exception error)when(error is not OutOfMemoryException)
        {MessageBox.Show(this,I18n.Display(error.Message),"Xiaomi Lyra",MessageBoxButtons.OK,MessageBoxIcon.Information);}
        RefreshStatus();
    }
    private void RefreshIdentities()
    {
        sendAccount=engine.XiaomiLyraIdentityStatus(false);
        receiveAccount=engine.XiaomiLyraIdentityStatus(true);
        string DescribeAccount(XiaomiLyraIdentityView identity)=>identity.Available?
            identity.DeviceId+(" " + I18n.Get("· Valid until", "e06310928e7a") + " ")+identity.Expires?.LocalDateTime.ToString("g"):
            I18n.Get("Creating an identity", "a535a1231bda");
        sendIdentity.Text=(I18n.Get("Send ·", "8f8ea99afda6") + " ")+DescribeAccount(sendAccount);
        receiveIdentity.Text=(I18n.Get("Received ·", "95c618a37ef9") + " ")+DescribeAccount(receiveAccount);
    }
    private void Import()
    {
        using var picker=new FolderBrowserDialog{Description=I18n.Get("Select folders with their own Xiaomi Lyra device identity", "9e46e8b3c0c5"),ShowNewFolderButton=false};
        if(picker.ShowDialog(this)!=DialogResult.OK)return;
        if(MessageBox.Show(this,(I18n.Get("Adopt the registered Xiaomi device identity from this folder locally?", "b108010c6eea") + "\n")+picker.SelectedPath,
            "Xiaomi identity",MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
        engine.ImportXiaomiLyraIdentity(new(picker.SelectedPath,true));RefreshIdentities();
    }
    private void Forget(int type)
    {
        if(MessageBox.Show(this,"Remove the selected stored Xiaomi device identity from MultiTunnelDL?",
            "Xiaomi identity",MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
        engine.ForgetXiaomiLyraIdentity(new(type,true));RefreshIdentities();
    }
    private void AddFiles()
    {
        using var picker=new OpenFileDialog{CheckFileExists=true,Multiselect=true,RestoreDirectory=true};
        if(picker.ShowDialog(this)!=DialogResult.OK)return;
        foreach(string path in picker.FileNames)
        {
            if(files.Count>=32)break;
            using var file=LocalShareFiles.Open(path);
            if(!files.Any(item=>string.Equals(item.Path,file.Name,StringComparison.OrdinalIgnoreCase)))
                files.Add(new(null,file.Name,Path.GetFileName(file.Name),file.Length));
        }
        RenderFiles();
    }
    private void AddJobs(IEnumerable<string> ids)
    {
        var jobs=engine.Snapshot().Jobs;
        foreach(string id in ids)
        {
            if(files.Count>=32)break;
            var job=jobs.FirstOrDefault(item=>item.Id==id&&item.Status=="Finished");
            if(job==null||!File.Exists(job.File)||files.Any(item=>item.Id==id))continue;
            using var file=LocalShareFiles.Open(job.File);
            files.Add(new(id,null,Path.GetFileName(file.Name),file.Length));
        }
    }
    private void ChooseJobs()
    {
        using var dialog=new Form();ServicesWindow.Style(dialog,I18n.Get("Ready downloads", "acd8b0003f39"),new Size(680,450));
        var rows=new ListView{Dock=DockStyle.Fill,CheckBoxes=true,View=View.Details,AccessibleName=I18n.Get("Select downloads", "073a73068d58")};
        rows.Columns.Add(I18n.Get("File name", "9b5378efc9fc"),430);rows.Columns.Add(I18n.Get("Size", "aedc3f80989a"),120);
        foreach(var item in engine.Snapshot().Jobs.Where(item=>item.Status=="Finished"&&File.Exists(item.File)).Take(2000))
            rows.Items.Add(new ListViewItem([Path.GetFileName(item.File),TheaterMediaOptionsWindow.Bytes(item.Bytes)]){Tag=item.Id});
        var ok=MainWindow.Button(I18n.Get("Apply", "936378b371b9"),true);ok.Dock=DockStyle.Bottom;ok.DialogResult=DialogResult.OK;
        dialog.Controls.AddRange([rows,ok]);dialog.AcceptButton=ok;
        if(dialog.ShowDialog(this)==DialogResult.OK)AddJobs(rows.CheckedItems.Cast<ListViewItem>().Select(row=>(string)row.Tag!));
        RenderFiles();
    }
    private void RenderFiles()
    {
        sendFiles.Items.Clear();
        foreach(var item in files)
            sendFiles.Items.Add(new ListViewItem([item.Name,TheaterMediaOptionsWindow.Bytes(item.Bytes),item.Id==null?I18n.Get("Local file", "1f4c4343d60b"):I18n.Get("Download history", "5b1d5fe428af")]){Tag=item});
    }
    private AdapterChoice SelectedAdapter()=>adapters.SelectedItem as AdapterChoice??throw new FormatException(I18n.Get("Select a local IPv4 adapter.", "9409647572ca"));
    private void StartSend()
    {
        var adapter=SelectedAdapter().Value;
        var request=new XiaomiLyraSendRequest(adapter.Address,peer.Text.Trim(),(int)port.Value,
            files.Where(item=>item.Id!=null).Select(item=>item.Id!).ToArray(),files.Where(item=>item.Path!=null).Select(item=>item.Path!).ToArray(),
            name.Text,(int)lanes.Value,adapter.Id);
        var review=engine.PreviewXiaomiLyraSend(request);
        if(MessageBox.Show(this,review.Files.Length+(" " + I18n.Get("Files ·", "ecc4b8a1c48d") + " ")+TheaterMediaOptionsWindow.Bytes(review.Bytes)+"\n"+
            review.Peer+":"+review.Port+"\n\n"+string.Join("\n",review.Files.Select(item=>item.Name)),
            "Xiaomi-Lyra-Dateifreigabe",MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)==DialogResult.Yes)
            engine.StartXiaomiLyraSend(request with{Revision=review.Revision,Confirm=true});
    }
    private void StartReceive()
    {
        var adapter=SelectedAdapter().Value;
        var request=new XiaomiLyraReceiveRequest(adapter.Address,peer.Text.Trim(),(int)port.Value,directory.Text,name.Text,
            (int)lanes.Value,(int)minutes.Value,(long)maximum.Value*1024*1024,adapter.Id);
        var review=engine.PreviewXiaomiLyraReceive(request);
        if(MessageBox.Show(this,review.Peer+":"+review.Port+"\n"+directory.Text+"\n"+
            TheaterMediaOptionsWindow.Bytes(review.MaximumBytes)+" · "+review.Minutes+(" " + I18n.Get("Minutes", "135cc4d303fb")),
            "Lyra-Empfangsfreigabe",MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)==DialogResult.Yes)
            engine.StartXiaomiLyraReceive(request with{Revision=review.Revision,Confirm=true});
    }
    private void Decide(bool allowed)
    {
        var current=engine.XiaomiLyraCurrent();
        if(current.Id==null||current.State!="approval"||current.Offer is not {} offer)return;
        if(allowed&&MessageBox.Show(this,(I18n.Get("Xiaomi device", "37a0825da2d4") + " ")+current.PeerName+" ("+current.DeviceId+")\n"+
            offer.Files.Length+(" " + I18n.Get("Files ·", "ecc4b8a1c48d") + " ")+TheaterMediaOptionsWindow.Bytes(offer.Bytes)+"\n\n"+
            string.Join("\n",offer.Files.Select(file=>file.Name)), "Lyra-Dateiangebot",
            MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
        engine.ApproveXiaomiLyra(new(current.Id,offer.Revision,allowed,true));
    }
    internal static bool Active(string state)=>state is "preparing" or "connecting" or "negotiating" or "listening" or "awaiting-recipient" or "approval" or "sending" or "receiving";
    internal static string Describe(XiaomiLyraStatus current)=>current.State switch
    {
        "preparing"=>I18n.Get("Checking files", "e46402077c6f"),"connecting"=>I18n.Get("Check Xiaomi account and device", "4fdc40799d31"),"negotiating"=>I18n.Get("Prepare file channels", "42320309c064"),
        "listening"=>I18n.Get("Wait for File Offer", "ee9ac48a0f06"),"awaiting-recipient"=>I18n.Get("Waiting for recipients", "c3bf61cda911"),"approval"=>I18n.Get("Confirm the file offer", "27ba48c86a6d"),
        "sending"=>(I18n.Get("Send ·", "8f8ea99afda6") + " ")+current.Completed+"/"+current.Total,"receiving"=>(I18n.Get("Received ·", "95c618a37ef9") + " ")+current.Completed+"/"+current.Total,
        "acknowledged"=>I18n.Get("Files confirmed", "bc78f5e89491"),"received"=>I18n.Get("Received files", "16c6b0b8a677"),"partial"=>I18n.Get("Partial transfer", "a1a1f765da76"),
        "cancelled"=>"Ended","failed"=>I18n.Get("Transfer failed", "baf43a7c2313"),_=>"Ready"
    };
    private void RefreshStatus()
    {
        if(IsDisposed||LocalUsers.Locked||LocalSessionGuard.Covered)return;
        var current=engine.XiaomiLyraCurrent();
        bool active=Active(current.State);
        foreach(var control in editing)control.Enabled=!active;
        forgetSend.Enabled=!active&&sendAccount.Available&&sendAccount.DeviceType==4;
        forgetReceive.Enabled=!active&&receiveAccount.Available;
        startSend.Enabled=!active&&sendAccount.Available&&files.Count>0;
        startReceive.Enabled=!active&&receiveAccount.Available;stop.Enabled=active;
        accept.Enabled=reject.Enabled=current.State=="approval";
        if(current.Offer is {} offer&&currentOffer!=offer.Revision)
        {
            currentOffer=offer.Revision;incomingFiles.Items.Clear();
            foreach(var file in offer.Files)incomingFiles.Items.Add(new ListViewItem([file.Name,TheaterMediaOptionsWindow.Bytes(file.Bytes),file.ExpectedSha256??""]));
        }
        progress.Value=current.TotalBytes>0?(int)Math.Clamp((double)current.Bytes/current.TotalBytes*1000,0,1000):0;
        status.Text=Describe(current)+(current.PeerName==null?"":" · "+current.PeerName)+(current.Issue==null?"":" · "+current.Issue);
    }
    private void History()
    {
        using var dialog=new Form();ServicesWindow.Style(dialog,I18n.Get("Xiaomi Lyra · History", "9935bdc6bcee"),new Size(850,450));
        var list=new ListView{Dock=DockStyle.Fill,View=View.Details,FullRowSelect=true,AccessibleName=I18n.Get("Lyra transmission course", "23274a70eafa")};
        list.Columns.Add(I18n.Get("Time", "74f24931f4dc"),140);list.Columns.Add(I18n.Get("Device", "b32db78620d9"),150);list.Columns.Add(I18n.Get("Direction", "73ea47c950ba"),100);list.Columns.Add("Status",160);list.Columns.Add(I18n.Get("Files", "09cce161bf4c"),240);
        foreach(var item in engine.XiaomiLyraHistory())list.Items.Add(new ListViewItem([item.Finished.LocalDateTime.ToString("g"),
            item.Peer,item.Direction=="send"?I18n.Get("Send", "079bef4e232f"):I18n.Get("Receive", "20f20868a0fe"),Describe(new(State:item.State)),string.Join(" · ",item.Files.Select(file=>file.Name))]));
        var close=MainWindow.Button(I18n.Get("Close", "b808f6e97075"));close.Dock=DockStyle.Bottom;close.DialogResult=DialogResult.Cancel;
        dialog.Controls.AddRange([list,close]);dialog.CancelButton=close;dialog.ShowDialog(this);
    }
}
