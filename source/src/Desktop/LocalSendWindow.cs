using MultiTunnelDL.Core;

internal sealed partial class LocalSendWindow:Form
{
    private sealed record Candidate(string? Id,string? Path,string Name,long Bytes,bool Folder=false);
    private readonly Engine engine;
    private readonly CancellationTokenSource lifetime=new();
    private readonly List<Candidate> selected=[];
    private LocalSendRoute[] alternateRoutes=[];
    private WindowsDirectLease? directLease;
    private string? primaryAdapterId;
    private readonly TextBox adapter=new(){Width=170,AccessibleName=I18n.Get("Own private IPv4 or IPv6 link local address", "005bbdae39fd"),PlaceholderText="Heimnetzadapter"};
    private readonly TextBox receiver=new(){Width=170,AccessibleName=I18n.Get("Private address of the recipient", "bc88be5e8105"),PlaceholderText=I18n.Get("Recipient IP", "f5dfe7534c72")};
    private readonly CheckBox resume=new(){Text=I18n.Get("Continue Interrupted MultiTunnelDL Files", "4475a78bf416"),AutoSize=true,Checked=true};
    private readonly NumericUpDown port=new(){Minimum=1,Maximum=65535,Value=53317,Width=84,AccessibleName="LocalSend-Port"};
    private readonly TextBox fingerprint=new(){Dock=DockStyle.Fill,AccessibleName=I18n.Get("Receiver's SHA-256 fingerprint", "3b56d31ce192"),MaxLength=95};
    private readonly TextBox pin=new(){Width=103,UseSystemPasswordChar=true,MaxLength=16,AccessibleName="LocalSend-PIN",PlaceholderText="Optional"};
    private readonly ListView files=new(){Dock=DockStyle.Fill,View=View.Details,FullRowSelect=true,MultiSelect=true,
        AccessibleName=I18n.Get("Selected files", "48c4e61ebf73")};
    private readonly Label status=new(){Dock=DockStyle.Fill,UseMnemonic=false,AutoEllipsis=true,AccessibleName=I18n.Get("Transmission status", "9ade74c8c05a")};
    private readonly ProgressBar progress=new(){Dock=DockStyle.Fill,Maximum=1000,AccessibleName=I18n.Get("Data sent", "c08954355d72")};
    private readonly Button verify=MainWindow.Button(I18n.Get("Test equipment …", "bcb184629c7b")),discover=MainWindow.Button(I18n.Get("Searching for equipment …", "f5b1259f1c4f")),
        send=MainWindow.Button(I18n.Get("Send …", "fcc2a19a906f"),true),stop=MainWindow.Button(I18n.Get("Stop", "268829685bf7"));
    private readonly System.Windows.Forms.Timer timer=new(){Interval=250};
    private CancellationTokenSource? running;
    private string? peerName;
    private bool busy,closing;
    internal LocalSendWindow(Engine engine,IEnumerable<string>? jobs=null,WindowsDirectEndpoint? endpoint=null,int? peerPort=null)
    {
        this.engine=engine;
        if(endpoint!=null){adapter.Text=endpoint.Adapter;receiver.Text=endpoint.Peer;primaryAdapterId=endpoint.AdapterId;}
        if(peerPort is >=1 and <=65535)port.Value=peerPort.Value;
        ServicesWindow.Style(this,I18n.Get("Files in the home network · LocalSend", "0adba012f685"),new Size(980,615));
        MinimumSize=new Size(640,460);FormBorderStyle=FormBorderStyle.Sizable;
        var top=new TableLayoutPanel{Dock=DockStyle.Top,AutoSize=true,ColumnCount=2,RowCount=3,Padding=new Padding(8)};
        top.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,180));top.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
        var addresses=new FlowLayoutPanel{AutoSize=true,Dock=DockStyle.Fill,WrapContents=true};
        var routeButton=MainWindow.Button(I18n.Get("Other ways …", "be7310639181"));
        routeButton.Click+=(_,_)=>Safe(()=>{
            WindowsDirectLease? prepared=null;
            if(LocalSendRouteChooser.Edit(this,engine,alternateRoutes,(int)port.Value,retain:lease=>prepared=lease) is {} routes)
            {
                if(routes.Length>0&&(string.IsNullOrWhiteSpace(adapter.Text)||string.IsNullOrWhiteSpace(receiver.Text)))
                {
                    var primary=routes[0];adapter.Text=primary.Adapter;receiver.Text=primary.Receiver;port.Value=primary.Port;
                    primaryAdapterId=primary.AdapterId;routes=routes[1..];
                }
                if(prepared!=null){directLease?.Dispose();directLease=prepared;}
                alternateRoutes=routes;routeButton.Text=routes.Length==0?I18n.Get("Other ways …", "be7310639181"):I18n.Get("Other ways (", "65285ff0a05c")+routes.Length+") …";
                ReleaseDirectIfUnused();
            }
        });
        addresses.Controls.AddRange([adapter,new Label{Text="→",AutoSize=true,Padding=new Padding(0,6,0,0)},receiver,
            new Label{Text="Port",AutoSize=true,Padding=new Padding(0,6,0,0)},port,verify,discover,routeButton]);
        ServicesWindow.Row(top,I18n.Get("Home network", "85b16dd40cad"),addresses,0);
        ServicesWindow.Row(top,I18n.Get("TLS fingerprint", "d8e363a56ae1"),fingerprint,1);
        var options=new FlowLayoutPanel{Dock=DockStyle.Fill,AutoSize=true,WrapContents=true};
        options.Controls.AddRange([pin,resume]);ServicesWindow.Row(top,I18n.Get("PIN/Transmission", "b2447097a8fe"),options,2);
        files.Columns.Add(I18n.Get("File", "e9028a569297"),390);files.Columns.Add(I18n.Get("Size", "aedc3f80989a"),110);files.Columns.Add(I18n.Get("Origin", "514fce97d257"),160);
        var buttons=new FlowLayoutPanel{Dock=DockStyle.Top,AutoSize=true,WrapContents=true,Padding=new Padding(8)};
        Button Add(string title,Action run)
        {
            var button=MainWindow.Button(title);button.Click+=(_,_)=>Safe(run);buttons.Controls.Add(button);return button;
        }
        var addFile=Add(I18n.Get("Add files …", "a71730265cd2"),ChooseFiles);
        var addFolder=Add(I18n.Get("Add folders …", "7a77602d30ee"),ChooseFolder);
        var addJobs=Add(I18n.Get("From download history …", "2d5c6a747ac5"),ChooseJobs);
        var sendText=MainWindow.Button(I18n.Get("Send text or link …", "aef14db4b3bd"));buttons.Controls.Add(sendText);
        var remove=Add(I18n.Get("Remove labelled", "016d5d61856c"),()=>{
            foreach(var row in files.SelectedItems.Cast<ListViewItem>().ToArray())
                if(row.Tag is Candidate candidate)selected.Remove(candidate);
            RenderFiles();
        });
        var history=Add(I18n.Get("History …", "5fb2f7b7bbf3"),History);
        var known=Add(I18n.Get("Storage equipment …", "62f98ca52521"),KnownPeers);
        var remember=Add(I18n.Get("Storage of equipment …", "21fd0182fae1"),RememberPeer);
        Add(I18n.Get("Receive …", "a0a272660300"),()=>{using var dialog=new LocalSendReceiveWindow(engine);dialog.ShowDialog(this);});
        buttons.Controls.AddRange([send,stop]);
        stop.Enabled=false;
        var bottom=new TableLayoutPanel{Dock=DockStyle.Bottom,Height=64,ColumnCount=1,RowCount=2,Padding=new Padding(8)};
        bottom.RowStyles.Add(new RowStyle(SizeType.Absolute,22));bottom.RowStyles.Add(new RowStyle(SizeType.Percent,100));
        bottom.Controls.Add(progress,0,0);bottom.Controls.Add(status,0,1);
        Controls.AddRange([files,bottom,buttons,top]);
        if(jobs!=null)AddJobs(jobs);
        RenderFiles();
        void ReleaseDirectIfUnused()
        {
            if(directLease is {} lease&&!lease.Includes(adapter.Text,receiver.Text,primaryAdapterId)&&
                !alternateRoutes.Any(route=>lease.Includes(route.Adapter,route.Receiver,route.AdapterId)))
            {lease.Dispose();directLease=null;}
        }
        void ClearPeer(){peerName=null;fingerprint.Clear();alternateRoutes=[];routeButton.Text=I18n.Get("Other ways …", "be7310639181");ReleaseDirectIfUnused();}
        adapter.TextChanged+=(_,_)=>{primaryAdapterId=null;ClearPeer();};
        receiver.TextChanged+=(_,_)=>ClearPeer();port.ValueChanged+=(_,_)=>ClearPeer();
        void Enable(bool enabled)
        {
            foreach(var control in new Control[]{adapter,receiver,port,fingerprint,pin,resume,verify,discover,routeButton,addFile,addFolder,addJobs,sendText,remove,known,remember,send})control.Enabled=enabled;
            stop.Enabled=!enabled;
        }
        async Task Run(Func<CancellationToken,Task> action)
        {
            if(busy || LocalSessionGuard.Covered)return;
            busy=true;Enable(false);
            using var operation=running=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
            try{await action(operation.Token);}
            catch(OperationCanceledException){if(!IsDisposed)status.Text=I18n.Get("The process is terminated.", "77ce6237bdfe");}
            catch(Exception error)when(error is not OutOfMemoryException)
            {if(!IsDisposed)status.Text=I18n.Display(error.Message);}
            finally
            {
                if(running==operation)running=null;
                busy=false;
                if(!IsDisposed && !closing)Enable(true);
            }
        }
        verify.Click+=async (_,_)=>await Run(async token=>{
            status.Text=I18n.Get("Check the selected private counterpart …", "2be8dc307ec1");
            var result=await engine.ReviewNearbyPeer(new(adapter.Text.Trim(),receiver.Text.Trim(),(int)port.Value,primaryAdapterId),token);
            if(IsDisposed || token.IsCancellationRequested)return;
            fingerprint.Text=result.Fingerprint;peerName=result.Name;
            status.Text=result.Name+" · LocalSend "+result.Version+(result.ResumeCapable?(" " + I18n.Get("· Block continuation available", "c42af9256b69")):"")+(" " + I18n.Get("· Confirm certificate fingerprint.", "0b93a01919d2"));
        });
        discover.Click+=async (_,_)=>await Run(async token=>{
            if(MessageBox.Show(this,"For eight seconds, search LocalSend devices via the chosen private home network adapter?",
                "Device search",MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
            status.Text=I18n.Get("Search LocalSend devices …", "893cfcd51531");
            var found=await engine.DiscoverNearby(new(adapter.Text.Trim(),(int)port.Value,Confirm:true,AdapterId:primaryAdapterId),token);
            if(IsDisposed || token.IsCancellationRequested || LocalSessionGuard.Covered)return;
            if(found.Length==0){status.Text=I18n.Get("No devices found. Receiver IP can be entered manually.", "948387ecf797");return;}
            using var dialog=new Form();
            ServicesWindow.Style(dialog,I18n.Get("LocalSend devices", "e6cfc1d75e86"),new Size(680,410));
            var list=new ListView{Dock=DockStyle.Fill,View=View.Details,FullRowSelect=true,MultiSelect=false,AccessibleName=I18n.Get("Found LocalSend devices", "869ea4777860")};
            list.Columns.Add("Name",275);list.Columns.Add(I18n.Get("Address", "79e5cf20de0b"),170);list.Columns.Add("Version",85);list.Columns.Add("Status",100);
            foreach(var peer in found)list.Items.Add(new ListViewItem([peer.Name,peer.Address+":"+peer.Port,peer.Version,"Unchecked"]){Tag=peer});
            var select=MainWindow.Button(I18n.Get("Selecting the device", "ebb648498b2d"),true);select.Dock=DockStyle.Bottom;select.Enabled=false;
            list.SelectedIndexChanged+=(_,_)=>select.Enabled=list.SelectedItems.Count==1;
            select.Click+=(_,_)=>dialog.DialogResult=DialogResult.OK;
            dialog.Controls.AddRange([list,select]);dialog.AcceptButton=select;
            if(dialog.ShowDialog(this)==DialogResult.OK && list.SelectedItems.Count==1 && list.SelectedItems[0].Tag is LocalSendFoundPeer chosen)
            {
                receiver.Text=chosen.Address;port.Value=chosen.Port;
                status.Text=I18n.Get("Device selected. Please check certificate on \"Check device\".", "743b9f5a2afe");
            }
        });
        async Task SendSelection(string? text,CancellationToken token)
        {
            var request=new LocalSendRequest(adapter.Text.Trim(),receiver.Text.Trim(),fingerprint.Text,
                text==null?selected.Select(item=>item.Id).OfType<string>().ToArray():null,
                text==null?selected.Where(item=>!item.Folder).Select(item=>item.Path).OfType<string>().ToArray():null,
                (int)port.Value,Text:text,Folders:text==null?selected.Where(item=>item.Folder).Select(item=>item.Path).OfType<string>().ToArray():null,
                AdapterId:primaryAdapterId,Alternatives:alternateRoutes,Resume:resume.Checked);
            var draft=engine.PreviewNearbySend(request);
            string names=string.Join(Environment.NewLine,draft.Files.Select(file=>file.Name+" · "+TheaterMediaOptionsWindow.Bytes(file.Bytes)));
            string what=text==null?draft.Files.Length+(" " + I18n.Get("Files", "09cce161bf4c")):I18n.Get("The message entered", "ba2197906880");
            if(MessageBox.Show(this,$"{what} an {peerName??draft.Receiver} ({draft.Receiver}:{draft.Port}) Send?\r\n\r\n"+
                names+("\r\n\r\n" + I18n.Get("Permitted ways", "160e51947490") + "\r\n")+string.Join("\r\n",(draft.Routes??[]).Select(route=>route.Adapter+" → "+route.Receiver+":"+route.Port))+
                (draft.Resume?("\r\n\r\n" + I18n.Get("Continue confirmed blocks with supported recipient.", "91246fa88b97")):"")+
                "\r\n\r\nTLS SHA-256\r\n"+draft.Fingerprint,
                "LocalSend transmission",MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
            token.ThrowIfCancellationRequested();
            string? code=pin.Text.Length==0?null:pin.Text;pin.Clear();
            var receipt=await engine.SendNearby(request with{Revision=draft.Revision,Confirm=true},code,token);
            if(IsDisposed)return;
            status.Text=ReceiptText(receipt.State)+(text==null?$" · {receipt.Files.Count(file=>file.State=="sent")} von {receipt.Files.Length} {I18n.Get("Files", "09cce161bf4c")}":(" " + I18n.Get("· Message", "3c5b747088ba")))+
                (receipt.Route==null?"":" · "+receipt.Route.Adapter+" → "+receipt.Route.Receiver)+(receipt.Issue==null?"":" · "+receipt.Issue);
        }
        send.Click+=async (_,_)=>await Run(token=>SendSelection(null,token));
        sendText.Click+=async (_,_)=>{
            if(busy || LocalSessionGuard.Covered)return;
            if(DeviceSharingWindow.AskText(this,I18n.Get("LocalSend · Text or Link", "381cf60712b7")) is {} text)
                await Run(token=>SendSelection(text,token));
        };
        stop.Click+=(_,_)=>running?.Cancel();
        timer.Tick+=(_,_)=>{
            if(!busy || IsDisposed || LocalSessionGuard.Covered)return;
            try
            {
                var state=engine.NearbyStatus();
                if(state.State is not ("checking" or "checking-route" or "reconnecting" or "awaiting-receiver" or "sending"))return;
                progress.Value=state.TotalBytes<=0?0:(int)Math.Clamp(state.Bytes*1000d/state.TotalBytes,0,1000);
                status.Text=ReceiptText(state.State)+(state.Name==null?"":" · "+state.Name)+
                    $" · {state.Finished}/{state.Total} Files"+(state.Route==null?"":" · "+state.Route.Adapter+" → "+state.Route.Receiver)+
                    (state.RouteChanges==0?"":" · "+state.RouteChanges+(" " + I18n.Get("Changes", "7959dbcfd4f6")));
            }
            catch(Exception error)when(error is IOException or UnauthorizedAccessException){}
        };
        timer.Start();
        FormClosing+=(_,args)=>{
            if(busy && !LocalSessionGuard.Covered && !closing &&
                MessageBox.Show(this,"Cancel the ongoing process?","LocalSend",
                    MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)
            {args.Cancel=true;return;}
            closing=true;lifetime.Cancel();timer.Stop();
        };
        FormClosed+=(_,_)=>{directLease?.Dispose();directLease=null;timer.Dispose();lifetime.Dispose();};
    }
    private void Safe(Action action)
    {
        if(busy || LocalSessionGuard.Covered)return;
        try{action();}
        catch(Exception error)when(error is not OutOfMemoryException){status.Text=I18n.Display(error.Message);}
    }
    private void RenderFiles()
    {
        files.BeginUpdate();
        try
        {
            files.Items.Clear();
            foreach(var item in selected)
                files.Items.Add(new ListViewItem(new[]{item.Name,TheaterMediaOptionsWindow.Bytes(item.Bytes),
                    item.Folder?I18n.Get("Local folder", "232bf113dc1b"):item.Id==null?I18n.Get("Local file", "1f4c4343d60b"):I18n.Get("Download history", "5b1d5fe428af")}){Tag=item});
        }
        finally{files.EndUpdate();}
        status.Text=selected.Count+(" " + I18n.Get("Entries selected", "4865962c9908"));
    }
    private void ChooseFolder()
    {
        using var picker=new FolderBrowserDialog{Description=I18n.Get("Choose folders with their subfolders", "aceea19e5942")};
        if(picker.ShowDialog(this)!=DialogResult.OK || selected.Count>=32)return;
        string folder=Path.TrimEndingDirectorySeparator(LocalShareFiles.ValidatePath(picker.SelectedPath));
        if(selected.Any(item=>item.Path!=null && item.Path.Equals(folder,StringComparison.OrdinalIgnoreCase)))return;
        if(folder.Length<=3)throw new FormatException(I18n.Get("Select a specific folder.", "fb8296d111f0"));
        var members=LocalSendProtocol.FolderFiles(folder).Take(33).ToArray();
        if(members.Length is <1 or >32)throw new FormatException(I18n.Get("The folder must contain 1 to 32 files.", "8575d832c29c"));
        selected.Add(new(null,folder,Path.GetFileName(folder),members.Sum(member=>new FileInfo(member.Path).Length),true));
        RenderFiles();
    }
    private void ChooseFiles()
    {
        using var picker=new OpenFileDialog{Multiselect=true,CheckFileExists=true,RestoreDirectory=true,Filter="All files|*.*"};
        if(picker.ShowDialog(this)!=DialogResult.OK)return;
        foreach(string path in picker.FileNames)
        {
            if(selected.Count>=32)break;
            using var input=LocalShareFiles.Open(path);
            if(selected.Any(item=>item.Path!=null && item.Path.Equals(input.Name,StringComparison.OrdinalIgnoreCase)))continue;
            selected.Add(new(null,input.Name,Path.GetFileName(input.Name),input.Length));
        }
        RenderFiles();
    }
    private void AddJobs(IEnumerable<string> ids)
    {
        var snapshot=engine.Snapshot();
        foreach(string id in ids)
        {
            if(selected.Count>=32)break;
            if(selected.Any(item=>item.Id==id))continue;
            var job=snapshot.Jobs.FirstOrDefault(item=>item.Id==id && item.Status=="Finished" && !string.IsNullOrWhiteSpace(item.File));
            if(job==null || !File.Exists(job.File))continue;
            try
            {
                using var input=LocalShareFiles.Open(job.File);
                selected.Add(new(job.Id,null,Path.GetFileName(input.Name),input.Length));
            }
            catch(Exception error)when(error is IOException or FormatException or UnauthorizedAccessException){}
        }
    }
    private void ChooseJobs()
    {
        using var dialog=new Form();
        ServicesWindow.Style(dialog,I18n.Get("Files from the download history", "5ddf5b326ee6"),new Size(690,530));
        dialog.FormBorderStyle=FormBorderStyle.Sizable;
        var list=new ListView{Dock=DockStyle.Fill,CheckBoxes=true,View=View.Details,FullRowSelect=true,AccessibleName=I18n.Get("Ready downloads", "acd8b0003f39")};
        list.Columns.Add(I18n.Get("File", "e9028a569297"),395);list.Columns.Add(I18n.Get("Size", "aedc3f80989a"),130);
        foreach(var job in engine.Snapshot().Jobs.Where(item=>item.Status=="Finished" && File.Exists(item.File)).Take(2000))
            list.Items.Add(new ListViewItem(new[]{Path.GetFileName(job.File),TheaterMediaOptionsWindow.Bytes(job.Bytes)}){Tag=job.Id});
        var add=MainWindow.Button(I18n.Get("Take over the selection", "09fed6d02fa8"),true);add.Dock=DockStyle.Bottom;add.DialogResult=DialogResult.OK;
        dialog.Controls.AddRange([list,add]);dialog.AcceptButton=add;
        if(dialog.ShowDialog(this)==DialogResult.OK)AddJobs(list.CheckedItems.Cast<ListViewItem>().Select(row=>(string)row.Tag!));
        RenderFiles();
    }
    private void History()
    {
        using var dialog=new Form();
        ServicesWindow.Style(dialog,I18n.Get("LocalSend history", "7a2363e35933"),new Size(920,475));
        dialog.FormBorderStyle=FormBorderStyle.Sizable;
        var list=new ListView{Dock=DockStyle.Fill,View=View.Details,FullRowSelect=true,AccessibleName=I18n.Get("LocalSend transmissions", "cf1ac4afdb30")};
        list.Columns.Add(I18n.Get("Time", "74f24931f4dc"),150);list.Columns.Add(I18n.Get("Peer", "6d1e0765218a"),125);list.Columns.Add(I18n.Get("Direction", "73ea47c950ba"),100);
        list.Columns.Add("Status",150);list.Columns.Add(I18n.Get("Files", "09cce161bf4c"),255);list.Columns.Add(I18n.Get("Interconnection lines", "e9b6c21a298f"),280);
        foreach(var receipt in engine.NearbyHistory())
            list.Items.Add(new ListViewItem(new[]{receipt.Finished.LocalDateTime.ToString("g"),receipt.Peer,
                receipt.Direction=="send"?I18n.Get("Sent", "4b6a7afab7b4"):I18n.Get("Receive", "20f20868a0fe"),ReceiptText(receipt.State),
                string.Join(" · ",receipt.Files.Select(file=>file.Name+" ("+ReceiptText(file.State)+")")),
                string.Join(" · ",(receipt.RoutesUsed??(receipt.Route is {} last?new[]{last}:Array.Empty<LocalSendRoute>())).Select(route=>route.Adapter+" → "+route.Receiver))}));
        var close=MainWindow.Button(I18n.Get("Close", "b808f6e97075"));close.Dock=DockStyle.Bottom;close.DialogResult=DialogResult.Cancel;
        dialog.Controls.AddRange([list,close]);dialog.CancelButton=close;dialog.ShowDialog(this);
    }
    private void KnownPeers()
    {
        using var dialog=new Form();
        ServicesWindow.Style(dialog,I18n.Get("Stored LocalSend devices", "0e8a6dbac11f"),new Size(850,440));
        dialog.FormBorderStyle=FormBorderStyle.Sizable;
        var list=new ListView{Dock=DockStyle.Fill,View=View.Details,FullRowSelect=true,MultiSelect=false,AccessibleName=I18n.Get("Storage equipment", "51bd4d3a3859")};
        list.Columns.Add("Name",225);list.Columns.Add(I18n.Get("Address", "79e5cf20de0b"),150);list.Columns.Add(I18n.Get("Local adapter", "f4ff1fed1e05"),140);list.Columns.Add(I18n.Get("TLS fingerprint", "d8e363a56ae1"),290);
        void Render()
        {
            list.Items.Clear();
            foreach(var peer in engine.NearbyPeers())
                list.Items.Add(new ListViewItem([peer.Name,peer.Address+":"+peer.Port,peer.Adapter,peer.Fingerprint]){Tag=peer});
        }
        var actions=new FlowLayoutPanel{Dock=DockStyle.Bottom,AutoSize=true,FlowDirection=FlowDirection.RightToLeft};
        var use=MainWindow.Button(I18n.Get("Select", "0bf1eddb22bf"),true);var remove=MainWindow.Button(I18n.Get("Remove …", "ffcb437988b3"));var close=MainWindow.Button(I18n.Get("Close", "b808f6e97075"));
        use.Enabled=remove.Enabled=false;
        list.SelectedIndexChanged+=(_,_)=>use.Enabled=remove.Enabled=list.SelectedItems.Count==1;
        use.Click+=(_,_)=>dialog.DialogResult=DialogResult.OK;close.DialogResult=DialogResult.Cancel;
        remove.Click+=(_,_)=>{
            if(list.SelectedItems.Count!=1 || list.SelectedItems[0].Tag is not LocalSendPeerPreset peer)return;
            if(MessageBox.Show(dialog,I18n.Get("Recorded entry for ‘", "d199f6545215")+peer.Name+I18n.Get("‘Remove?’", "33d13a5c66d8"),"LocalSend",
                MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
            try{engine.RemoveNearbyPeer(new(peer.Id,peer.Fingerprint,true));Render();}
            catch(Exception error)when(error is not OutOfMemoryException){MessageBox.Show(dialog,error.Message,"LocalSend");}
        };
        actions.Controls.AddRange([close,use,remove]);dialog.Controls.AddRange([list,actions]);dialog.AcceptButton=use;dialog.CancelButton=close;
        Render();
        if(dialog.ShowDialog(this)==DialogResult.OK && list.SelectedItems.Count==1 && list.SelectedItems[0].Tag is LocalSendPeerPreset chosen)
        {
            adapter.Text=chosen.Adapter;receiver.Text=chosen.Address;port.Value=chosen.Port;
            fingerprint.Text=chosen.Fingerprint;peerName=chosen.Name;
            status.Text=I18n.Get("The TLS fingerprint is matched when sent.", "112666080dd2");
        }
    }
    private void RememberPeer()
    {
        using var dialog=new Form();
        ServicesWindow.Style(dialog,I18n.Get("Store LocalSend device", "ba9ff73d8078"),new Size(540,225));
        var labels=new Label{Dock=DockStyle.Top,Height=42,UseMnemonic=false,Text=I18n.Get("Give the confirmed device a name.", "248d79644505")};
        var name=new TextBox{Dock=DockStyle.Top,MaxLength=100,Text=peerName??"",AccessibleName=I18n.Get("Device name", "a3865c570e51")};
        var save=MainWindow.Button(I18n.Get("Save", "f6b2ff39f540"),true);save.Dock=DockStyle.Bottom;save.DialogResult=DialogResult.OK;
        dialog.Controls.AddRange([name,labels,save]);dialog.AcceptButton=save;
        if(dialog.ShowDialog(this)!=DialogResult.OK)return;
        var request=new LocalSendPeerChange(name.Text,adapter.Text.Trim(),receiver.Text.Trim(),(int)port.Value,fingerprint.Text);
        var review=engine.PreviewNearbyPeerChange(request);
        string note=review.ReplacingFingerprint?I18n.Get("Replace the previous certificate fingerprint?", "ab5af764e2a5"):I18n.Get("Save the device entry?", "82d07a837f51");
        if(MessageBox.Show(this,note+"\r\n"+review.Peer.Name+" · "+review.Peer.Address+":"+review.Peer.Port+
            "\r\nTLS SHA-256\r\n"+review.Peer.Fingerprint,"LocalSend",MessageBoxButtons.YesNo,MessageBoxIcon.Question,
            MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
        var saved=engine.SaveNearbyPeer(request with{Revision=review.Revision,Confirm=true});
        peerName=saved.Name;status.Text=I18n.Get("Device stored.", "000fff7fab44");
    }
    private static string ReceiptText(string state)=>state switch
    {
        "checking"=>I18n.Get("Checking files", "e46402077c6f"),"checking-route"=>I18n.Get("Checking for connection paths", "7052348766d6"),"reconnecting"=>I18n.Get("Re-established confirmed connection", "ac8a23b11bbc"),
        "awaiting-receiver"=>I18n.Get("Wait for recipients", "4351efeea83a"),"sending"=>I18n.Get("Transmission is ongoing", "65a3999ef606"),"finished"=>"Finished",
        "sent"=>I18n.Get("Sent", "4b6a7afab7b4"),"partial"=>I18n.Get("Partially finished", "fd3650dbd24a"),"rejected"=>I18n.Get("Rejected", "a9148e8654e8"),"no-transfer"=>I18n.Get("No files requested", "a6b0642c915e"),
        "not-requested"=>I18n.Get("Not requested", "3a42f60c1973"),"not-sent"=>I18n.Get("Not sent", "1e471ce08e5e"),"cancelled"=>"Canceled",
        "interrupted"=>I18n.Get("Interrupted", "d8135c8fc9ca"),"received"=>I18n.Get("Receive", "20f20868a0fe"),_=>I18n.Get("Error", "f6cc01cb7edb")
    };
}
