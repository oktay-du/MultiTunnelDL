using MultiTunnelDL.Core;

internal sealed class LocalSendReceiveWindow:Form
{
    private readonly Engine engine;
    private readonly TextBox adapter=new(){Width=170,PlaceholderText="Heimnetzadapter",AccessibleName=I18n.Get("Own private IPv4 or IPv6 link local address", "005bbdae39fd")};
    private readonly TextBox sender=new(){Width=170,PlaceholderText=I18n.Get("Transmitter IP", "ba6eeb8e91b8"),AccessibleName=I18n.Get("Private address of the sender", "bdfc2ad1e896")};
    private readonly NumericUpDown port=new(){Minimum=1,Maximum=65535,Value=53317,Width=86,AccessibleName="LocalSend-Port"};
    private readonly TextBox folder=new(){Dock=DockStyle.Fill,AccessibleName=I18n.Get("Receiving folders", "9840d0dec9d2")};
    private readonly NumericUpDown minutes=new(){Minimum=1,Maximum=120,Value=10,Width=85,AccessibleName=I18n.Get("Reception time in minutes", "0c101cd69665")};
    private readonly NumericUpDown maximum=new(){Minimum=1,Maximum=131072,Value=1024,Width=100,AccessibleName=I18n.Get("Storage limit in MiB", "068d038d9c79")};
    private readonly CheckBox requirePin=new(){Text=I18n.Get("Require PIN for registration", "bcb5879ab00b"),Checked=true,AutoSize=true};
    private readonly CheckBox resume=new(){Text=I18n.Get("Keep the tested blocks when changing connections", "37da92b1a670"),Checked=true,AutoSize=true};
    private readonly Button routeButton=MainWindow.Button(I18n.Get("Other ways …", "be7310639181"));
    private LocalSendRoute[] alternateRoutes=[];
    private WindowsDirectLease? directLease;
    private string? primaryAdapterId;
    private readonly TextBox senderFingerprint=new(){Dock=DockStyle.Fill,AccessibleName=I18n.Get("Optional TLS fingerprint of the transmitter", "888c826cb7d9")};
    private readonly TextBox sessionDetails=new(){Multiline=true,ReadOnly=true,Dock=DockStyle.Fill,ScrollBars=ScrollBars.Vertical,AccessibleName=I18n.Get("Release addresses, PIN and certificate", "416caf6e2d24")};
    private readonly TextBox message=new(){Multiline=true,ReadOnly=true,Dock=DockStyle.Fill,ScrollBars=ScrollBars.Vertical,AccessibleName=I18n.Get("Text message or link", "3bf91dbf4c16")};
    private readonly Panel messagePanel=new(){Dock=DockStyle.Bottom,Height=124,Padding=new Padding(8),Visible=false};
    private readonly ListView offers=new(){Dock=DockStyle.Fill,CheckBoxes=true,View=View.Details,FullRowSelect=true,
        AccessibleName=I18n.Get("Files in the incoming login", "04a582984d10")};
    private readonly Label status=new(){Dock=DockStyle.Fill,AutoEllipsis=true,UseMnemonic=false,AccessibleName=I18n.Get("Receipt status", "05cba19af4b4")};
    private readonly ProgressBar progress=new(){Maximum=1000,Dock=DockStyle.Fill,AccessibleName=I18n.Get("Data received", "6529016b4047")};
    private readonly Button open=MainWindow.Button(I18n.Get("Start reception …", "4bbe029fc20f"),true),stop=MainWindow.Button(I18n.Get("End of reception", "d272240e9dbb")),
        accept=MainWindow.Button(I18n.Get("Accept selection …", "63f4bcda9224"),true),reject=MainWindow.Button(I18n.Get("Decline", "7be75ced7162")),browse=MainWindow.Button(I18n.Get("Folder …", "779b440cbf2e"));
    private readonly System.Windows.Forms.Timer timer=new(){Interval=250};
    private readonly CancellationTokenSource lifetime=new();
    private LocalSendReceiveStart? started;
    private LocalSendIncoming? current;
    private bool working,allowClose;
    private string? issue;
    internal LocalSendReceiveWindow(Engine engine)
    {
        this.engine=engine;
        ServicesWindow.Style(this,I18n.Get("LocalSend · Receive files & messages", "0ec049b41258"),new Size(970,665));
        FormBorderStyle=FormBorderStyle.Sizable;MinimumSize=new Size(650,490);
        folder.Text=engine.Snapshot().Settings.Folder;
        var top=new TableLayoutPanel{ColumnCount=2,RowCount=6,AutoSize=true,Dock=DockStyle.Top,Padding=new Padding(8)};
        top.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,185));top.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
        var addresses=new FlowLayoutPanel{Dock=DockStyle.Fill,AutoSize=true,WrapContents=true};
        addresses.Controls.AddRange([adapter,new Label{Text="←",AutoSize=true,Padding=new Padding(0,6,0,0)},sender,
            new Label{Text="Port",AutoSize=true,Padding=new Padding(0,6,0,0)},port,routeButton]);
        routeButton.Click+=(_,_)=>{
            try
            {
                WindowsDirectLease? prepared=null;
                if(LocalSendRouteChooser.Edit(this,engine,alternateRoutes,(int)port.Value,receive:true,retain:lease=>prepared=lease) is {} routes)
                {
                    if(routes.Length>0&&(string.IsNullOrWhiteSpace(adapter.Text)||string.IsNullOrWhiteSpace(sender.Text)))
                    {
                        var primary=routes[0];adapter.Text=primary.Adapter;sender.Text=primary.Receiver;port.Value=primary.Port;
                        primaryAdapterId=primary.AdapterId;routes=routes[1..];
                    }
                    if(prepared!=null){directLease?.Dispose();directLease=prepared;}
                    alternateRoutes=routes;routeButton.Text=routes.Length==0?I18n.Get("Other ways …", "be7310639181"):I18n.Get("Other ways (", "65285ff0a05c")+routes.Length+") …";
                    ReleaseDirectIfUnused();
                }
            }
            catch(Exception error)when(error is not OutOfMemoryException){status.Text=I18n.Display(error.Message);}
        };
        void ReleaseDirectIfUnused()
        {
            if(directLease is {} lease&&!lease.Includes(adapter.Text,sender.Text,primaryAdapterId)&&
                !alternateRoutes.Any(route=>lease.Includes(route.Adapter,route.Receiver,route.AdapterId)))
            {lease.Dispose();directLease=null;}
        }
        void ClearRoutes(){alternateRoutes=[];routeButton.Text=I18n.Get("Other ways …", "be7310639181");ReleaseDirectIfUnused();}
        adapter.TextChanged+=(_,_)=>{primaryAdapterId=null;ClearRoutes();};
        sender.TextChanged+=(_,_)=>ClearRoutes();port.ValueChanged+=(_,_)=>ClearRoutes();
        ServicesWindow.Row(top,I18n.Get("Home network", "85b16dd40cad"),addresses,0);
        var destination=new TableLayoutPanel{Dock=DockStyle.Fill,AutoSize=true,ColumnCount=2};
        destination.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));destination.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        destination.Controls.Add(folder,0,0);destination.Controls.Add(browse,1,0);
        ServicesWindow.Row(top,I18n.Get("Memory folders", "b7667dc1bc5c"),destination,1);
        var caps=new FlowLayoutPanel{Dock=DockStyle.Fill,AutoSize=true,WrapContents=true};
        caps.Controls.AddRange([minutes,new Label{Text=I18n.Get("Minutes", "135cc4d303fb"),AutoSize=true,Padding=new Padding(0,6,0,0)},maximum,
            new Label{Text="MiB",AutoSize=true,Padding=new Padding(0,6,0,0)}]);
        ServicesWindow.Row(top,I18n.Get("Duration and storage limit", "25b9a8f12a3b"),caps,2);
        var options=new FlowLayoutPanel{Dock=DockStyle.Fill,AutoSize=true,WrapContents=true};
        options.Controls.AddRange([requirePin,resume]);ServicesWindow.Row(top,I18n.Get("Sign-in", "32ddf6ae0bab"),options,3);
        ServicesWindow.Row(top,I18n.Get("Transmitter certificate (optional)", "1c08b4a8ebe8"),senderFingerprint,4);
        var details=new Panel{Dock=DockStyle.Top,Height=112,Padding=new Padding(8,2,8,4)};
        details.Controls.Add(sessionDetails);
        var actions=new FlowLayoutPanel{Dock=DockStyle.Top,AutoSize=true,Padding=new Padding(8),WrapContents=true};
        actions.Controls.AddRange([open,stop,accept,reject]);
        offers.Columns.Add(I18n.Get("File", "e9028a569297"),385);offers.Columns.Add(I18n.Get("Size", "aedc3f80989a"),120);offers.Columns.Add(I18n.Get("Type", "1b024183cb33"),155);offers.Columns.Add(I18n.Get("Checksum", "86da55c6b6f8"),110);
        var bottom=new TableLayoutPanel{Dock=DockStyle.Bottom,Height=65,ColumnCount=1,RowCount=2,Padding=new Padding(8)};
        bottom.RowStyles.Add(new RowStyle(SizeType.Absolute,22));bottom.RowStyles.Add(new RowStyle(SizeType.Percent,100));
        bottom.Controls.Add(progress,0,0);bottom.Controls.Add(status,0,1);
        var messageActions=new FlowLayoutPanel{Dock=DockStyle.Bottom,AutoSize=true};
        var copy=MainWindow.Button(I18n.Get("Copy text", "572cb2041d35"));
        copy.Click+=(_,_)=>{
            if(!LocalSessionGuard.Covered && !LocalUsers.Locked && message.Text.Length>0)
                try{Clipboard.SetText(message.Text);}catch(System.Runtime.InteropServices.ExternalException){status.Text=I18n.Get("Intermediate storage is not available.", "738db2775e2c");}
        };
        messageActions.Controls.Add(copy);messagePanel.Controls.AddRange([message,messageActions]);
        Controls.AddRange([offers,messagePanel,bottom,actions,details,top]);
        browse.Click+=(_,_)=>{
            using var picker=new FolderBrowserDialog{SelectedPath=folder.Text,Description=I18n.Get("Selecting the receiving folder", "8f7198fb9ed3")};
            if(picker.ShowDialog(this)==DialogResult.OK)folder.Text=picker.SelectedPath;
        };
        open.Click+=async (_,_)=>await Run(async ()=>{
            var request=new LocalSendReceiveRequest(adapter.Text.Trim(),sender.Text.Trim(),folder.Text,
                (int)port.Value,(int)minutes.Value,(long)maximum.Value*1048576,requirePin.Checked,
                string.IsNullOrWhiteSpace(senderFingerprint.Text)?null:senderFingerprint.Text,
                AdapterId:primaryAdapterId,Alternatives:alternateRoutes.Select(route=>new LocalSendReceiveRoute(route.Adapter,route.Receiver,route.Port,route.AdapterId)).ToArray(),
                Resume:resume.Checked);
            var review=engine.PreviewNearbyReceive(request);
            if(MessageBox.Show(this,$"{I18n.Get("Files of", "1f13b605cfd2")} {review.Sender} {I18n.Get("For", "cd23c4c603b3")} {review.Minutes} Received minutes?\r\n\r\n"+
                $"Folders: {request.Directory}\r\nSpeicherlimit: {TheaterMediaOptionsWindow.Bytes(review.MaximumBytes)}\r\n"+
                "Empfangswege\r\n"+string.Join("\r\n",(review.Routes??[]).Select(route=>route.Adapter+" ← "+route.Sender+" · Port "+route.Port))+"\r\n"+
                (review.Resume?(I18n.Get("Tested blocks can be continued on a compatible multitunnelDL transmitter.", "f3fbada4c369") + "\r\n"):"")+
                I18n.Get("Any incoming file list must then be accepted.", "4a6c70bf318e"),"LocalSend reception",
                MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
            started=await engine.StartNearbyReceive(request with{Revision=review.Revision,Confirm=true},lifetime.Token);
            if(IsDisposed)return;
            sessionDetails.Text=$"{started.Address} · Port {started.Port} {I18n.Get("· up to", "53ce79cba12a")} {started.Until.LocalDateTime:t}\r\n"+
                string.Join("\r\n",(started.Routes??[]).Select(route=>route.Adapter+" ← "+route.Sender+" · Port "+route.Port))+"\r\n"+
                "PIN "+(started.PairingCode??I18n.Get("Not required", "c8dc76e0c26d"))+"\r\nTLS SHA-256 "+started.Fingerprint;
        });
        stop.Click+=async (_,_)=>await Run(Stop);
        accept.Click+=(_,_)=>Decide(true);
        reject.Click+=(_,_)=>Decide(false);
        timer.Tick+=(_,_)=>RefreshView();
        FormClosing+=async (_,args)=>{
            if(allowClose)return;
            LocalSendReceiveStatus view;
            try{view=engine.NearbyReceiveStatus();}
            catch(Exception error)when(error is IOException or UnauthorizedAccessException)
            {
                args.Cancel=true;
                await Run(Stop);
                allowClose=true;Close();return;
            }
            if(view.Id==null || view.State=="stopped"){allowClose=true;return;}
            if(!LocalSessionGuard.Covered && MessageBox.Show(this,"Can LocalSend Reception be terminated?","Receiving",
                MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)
            {args.Cancel=true;return;}
            args.Cancel=true;
            await Run(Stop);
            allowClose=true;Close();
        };
        FormClosed+=(_,_)=>{directLease?.Dispose();directLease=null;timer.Stop();timer.Dispose();lifetime.Cancel();lifetime.Dispose();};
        timer.Start();RefreshView();
    }
    private async Task Run(Func<Task> action)
    {
        if(working)return;
        working=true;issue=null;
        try{await action();}
        catch(Exception error)when(error is not OutOfMemoryException){if(!IsDisposed)status.Text=issue=error.Message;}
        finally{working=false;if(!IsDisposed)RefreshView();}
    }
    private async Task Stop()
    {
        string? id=started?.Id;
        if(id==null && !LocalSessionGuard.Covered)
            try{id=engine.NearbyReceiveStatus().Id;}
            catch(Exception error)when(error is IOException or UnauthorizedAccessException){}
        if(id!=null)await engine.StopNearbyReceive(new(id,true),CancellationToken.None);
        started=null;sessionDetails.Clear();
    }
    private void Decide(bool receive)
    {
        if(working || current==null || LocalSessionGuard.Covered)return;
        try
        {
            issue=null;
            var state=engine.NearbyReceiveStatus();
            if(state.Id==null || state.Pending?.Revision!=current.Revision)throw new FormatException(I18n.Get("The file login has already been changed.", "7f94207f08fc"));
            string[] ids=receive?offers.CheckedItems.Cast<ListViewItem>().Select(row=>(string)row.Tag!).ToArray():[];
            if(receive && ids.Length==0){status.Text=I18n.Get("Mark at least one file.", "f6de78abf89c");return;}
            string prompt=receive?(current.Files.Length==1 && current.Files[0].Message!=null?$"Message from {current.Name} accept?":
                $"{ids.Length} Files of {current.Name} accept?"):I18n.Get("Reject this notification?", "334c73f28fd0");
            if(MessageBox.Show(this,prompt,"LocalSend",MessageBoxButtons.YesNo,MessageBoxIcon.Question,
                MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
            engine.ApproveNearbyReceive(new(state.Id,current.Id,current.Revision,ids,true));
            RefreshView();
        }
        catch(Exception error)when(error is not OutOfMemoryException){status.Text=issue=error.Message;}
    }
    private void RefreshView()
    {
        if(IsDisposed)return;
        try
        {
            if(LocalSessionGuard.Covered || LocalUsers.Locked)
            {
                sessionDetails.Clear();offers.Items.Clear();current=null;message.Clear();messagePanel.Visible=false;return;
            }
            var view=engine.NearbyReceiveStatus();
            bool active=view.Id!=null && view.State!="stopped";
            foreach(var control in new Control[]{adapter,sender,port,routeButton,folder,browse,minutes,maximum,requirePin,resume,senderFingerprint,open})
                control.Enabled=!active && !working;
            stop.Enabled=active && !working;
            accept.Enabled=reject.Enabled=view.Pending!=null && !working;
            if(current?.Revision!=view.Pending?.Revision)
            {
                current=view.Pending;offers.Items.Clear();
                if(current!=null)
                    foreach(var file in current.Files)
                        offers.Items.Add(new ListViewItem(new[]{file.Name,TheaterMediaOptionsWindow.Bytes(file.Bytes),file.Type,
                            file.ExpectedSha256==null?I18n.Get("No indication", "665ee870af68"):"SHA-256"}){Tag=file.Id,Checked=true});
            }
            string text=current?.Files.FirstOrDefault()?.Message??view.LastMessage??"";
            if(message.Text!=text)message.Text=text;
            messagePanel.Visible=text.Length>0;
            progress.Value=view.MaximumBytes<=0?0:(int)Math.Clamp(view.ReceivedBytes*1000d/view.MaximumBytes,0,1000);
            status.Text=issue??(view.State switch
            {
                "waiting"=>I18n.Get("Ready · Waiting for registration", "0d53a177e2f8"),
                "awaiting-approval"=>(I18n.Get("Notification of", "7b59fb484ac4") + " ")+current?.Name+(" " + I18n.Get("· Select files for acceptance", "770b8779e5ed")),
                "receiving"=>(I18n.Get("Received files ·", "b76cdc1af7b0") + " ")+TheaterMediaOptionsWindow.Bytes(view.ReceivedBytes)+" · "+view.CompletedFiles+" fertig"+
                    (view.Resumable?(" " + I18n.Get("· Continuation active", "f86a27e899ca")):"")+(view.Route==null?"":" · "+view.Route.Adapter+" ← "+view.Route.Sender),
                _=>I18n.Get("Reception off-set", "1ae7f88f5ebc")
            });
            if(!active && started!=null){started=null;sessionDetails.Clear();}
        }
        catch(Exception error)when(error is IOException or UnauthorizedAccessException){status.Text=I18n.Display(error.Message);}
    }
}
