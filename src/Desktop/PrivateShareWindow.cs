using MultiTunnelDL.Core;

internal sealed class PrivateShareWindow:Form
{
    private sealed record AdapterChoice(LocalLinkAdapter Adapter)
    {public override string ToString()=>Adapter.Name+" · "+Adapter.Address;}
    private sealed record Selection(string Value,int Kind,string Name){public override string ToString()=>Name;}
    private readonly Engine engine;
    private readonly bool nfs;
    private readonly List<string> items=[],paths=[],folders=[];
    private readonly ComboBox adapters=new(){DropDownStyle=ComboBoxStyle.DropDownList,Width=320,AccessibleName="Freigabeadapter"};
    private readonly TextBox peer=new(){Width=180,PlaceholderText="Gegenstellen-IP",AccessibleName=I18n.Get("Recipient IP", "f5dfe7534c72")};
    private readonly TextBox name=new(){Width=185,MaxLength=80,AccessibleName=I18n.Get("Release name", "7b63977e0385")};
    private readonly NumericUpDown port=new(){Minimum=0,Maximum=65535,Width=70,AccessibleName=I18n.Get("File service port, 0 automatically", "a492783f6aa4")};
    private readonly NumericUpDown mapper=new(){Minimum=0,Maximum=65535,Width=70,AccessibleName=I18n.Get("RPC Binder port, 0 automatically", "aaa45579a98a")};
    private readonly ComboBox nfsVersion=new(){DropDownStyle=ComboBoxStyle.DropDownList,Width=100,AccessibleName="NFS-Version"};
    private readonly CheckBox nfsTls=new(){Text="TLS 1.3",AutoSize=true};
    private readonly TextBox nfsClientPin=new(){Width=300,PlaceholderText=I18n.Get("Optional client SHA-256 fingerprint", "ade33d7733be"),AccessibleName="NFS-TLS-Clientfingerabdruck"};
    private readonly ComboBox nfsSecurity=new(){DropDownStyle=ComboBoxStyle.DropDownList,Width=110,AccessibleName=I18n.Get("NFS registration protection", "2011a760655c")};
    private readonly TextBox nfsKerberosServer=new(){Width=200,PlaceholderText="server.example.org",AccessibleName=I18n.Get("NFS-Kerberos service name", "267bd69c3b8c")};
    private readonly TextBox nfsKerberosPrincipal=new(){Width=220,PlaceholderText="DOMAIN\\User or user@REALM",AccessibleName=I18n.Get("Allowed Windows domain identity", "7c6953dc9c26")};
    private readonly NumericUpDown mount=new(){Minimum=0,Maximum=65535,Width=70,AccessibleName=I18n.Get("NFS-MOUNT port, 0 automatically", "678b7797d454")};
    private readonly NumericUpDown uid=new(){Minimum=0,Maximum=uint.MaxValue,Value=1000,Width=100,AccessibleName=I18n.Get("Allowed NFS User ID", "6fac10342d27")};
    private readonly NumericUpDown gid=new(){Minimum=0,Maximum=uint.MaxValue,Value=1000,Width=100,AccessibleName=I18n.Get("Allowed NFS group ID", "5adaf4b3a9dc")};
    private readonly NumericUpDown minutes=new(){Minimum=1,Maximum=120,Value=15,Width=65,AccessibleName=I18n.Get("Release time in minutes", "6833d37ca975")};
    private readonly NumericUpDown maximum=new(){Minimum=1,Maximum=1048576,Value=1024,Width=90,AccessibleName=I18n.Get("Reception limit in MiB", "ec8889fd5deb")};
    private readonly ComboBox security=new(){DropDownStyle=ComboBoxStyle.DropDownList,Width=210,AccessibleName=I18n.Get("SMB encryption", "c72d820e5cc8")};
    private readonly CheckBox receive=new(){Text=I18n.Get("Received files", "16c6b0b8a677"),AutoSize=true};
    private readonly CheckBox packages=new(){Text=I18n.Get("Accept folder packages", "b580cb24c4b9"),AutoSize=true,AccessibleDescription=I18n.Get("Confirm full prepared folders as a common package.", "55e8ef59937c")};
    private readonly CheckBox discovery=new(){Text=I18n.Get("Findable for selected counterpart", "f6b77f290d86"),AutoSize=true};
    private readonly CheckBox smbMultichannel=new(){Text=I18n.Get("SMB3 multichannel", "83c6c69ace47"),AutoSize=true};
    private readonly CheckBox smbKerberos=new(){Text=I18n.Get("Windows Kerberos (Domain)", "6395b768aae0"),AutoSize=true};
    private readonly TextBox smbService=new(){Width=220,PlaceholderText="cifs/server.example.org",AccessibleName="Kerberos-Dienstprinzipal"};
    private readonly TextBox smbPrincipal=new(){Width=220,PlaceholderText=I18n.Get("user@REALM", "d8fdadce3cec"),AccessibleName=I18n.Get("Permitted Kerberos user", "2f8489c417c8")};
    private SmbChannelRoute[] smbChannelRoutes=[];
    private readonly TextBox directory=new(){Dock=DockStyle.Fill,ReadOnly=true,AccessibleName=I18n.Get("Receiving folders", "9840d0dec9d2")};
    private readonly ListBox files=new(){Dock=DockStyle.Fill,SelectionMode=SelectionMode.MultiExtended,AccessibleName=I18n.Get("Own release files", "5c2afb4d64a0")};
    private readonly ListView staged=new(){View=View.Details,Dock=DockStyle.Fill,FullRowSelect=true,MultiSelect=false,AccessibleName=I18n.Get("Prepared files and folder packages", "4d3aa70f2e16")};
    private readonly TextBox address=new(){Dock=DockStyle.Fill,ReadOnly=true,AccessibleName=I18n.Get("Release address", "6b824eb55a2d")};
    private readonly TextBox offer=new(){Dock=DockStyle.Fill,ReadOnly=true,AccessibleName=I18n.Get("File offering with size and remaining time", "db60ca5d4a24")};
    private readonly Label status=new(){Dock=DockStyle.Fill,UseMnemonic=false,AutoEllipsis=true,Height=35,AccessibleName=I18n.Get("Release status", "b87d569987a5")};
    private readonly Button start=MainWindow.Button(I18n.Get("Start release …", "a388430b5225"),true),stop=MainWindow.Button(I18n.Get("Exit", "60935a92d7da")),
        access=MainWindow.Button(I18n.Get("Show access …", "11fd5e8cb3d9")),accept=MainWindow.Button(I18n.Get("Accepting the file", "b7a97b929841"),true),decline=MainWindow.Button(I18n.Get("Decline", "7be75ced7162")),
        publish=MainWindow.Button(I18n.Get("Take over the finished file …", "0ebcb1611bc4"),true);
    private readonly System.Windows.Forms.Timer timer=new(){Interval=300};
    private readonly CancellationTokenSource lifetime=new();
    private readonly Control[] editable;
    private bool busy;
    private string[] stagedRevisions=[];
    internal PrivateShareWindow(Engine engine,bool nfs,IEnumerable<string>? selected=null,WindowsDirectEndpoint? endpoint=null)
    {
        this.engine=engine;this.nfs=nfs;items.AddRange((selected??[]).Take(32));
        ServicesWindow.Style(this,nfs?I18n.Get("Release NFS folders", "2605f08aaca3"):I18n.Get("Release SMB folders", "17721b8a9766"),new Size(990,690));
        MinimumSize=new Size(680,480);FormBorderStyle=FormBorderStyle.Sizable;
        name.Text=nfs?"/MultiTunnelDL":"MultiTunnelDL";
        security.Items.AddRange([I18n.Get("SMB3 · Encrypted", "6b5a96c8473e"),I18n.Get("SMB3 · Signed", "05136499265d"),I18n.Get("SMB2/3 · Signed", "e15a2ea31c52")]);security.SelectedIndex=0;
        nfsVersion.Items.AddRange(["3","4.0","4.1","4.2"]);nfsVersion.SelectedIndex=0;
        nfsSecurity.Items.AddRange(["auth-sys","krb5","krb5i","krb5p"]);nfsSecurity.SelectedIndex=0;
        var root=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=1,RowCount=4,Padding=new Padding(10)};
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));root.RowStyles.Add(new RowStyle(SizeType.Percent,100));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));root.RowStyles.Add(new RowStyle(SizeType.AutoSize));Controls.Add(root);
        Button refresh=Button(I18n.Get("Refresh", "96bf0098166f"),Adapters),standard=Button("Standardports",()=>
        {port.Value=nfs?2049:445;if(nfs&&nfsVersion.Text=="3"){mapper.Value=111;mount.Value=20048;}});
        var folder=Button(I18n.Get("Folder …", "779b440cbf2e"),ChooseDirectory);
        var setup=Grid(nfs?8:7);
        Row(setup,0,"Adapter",Bar(adapters,refresh));Row(setup,1,I18n.Get("Peer", "6d1e0765218a"),Bar(peer,new Label{Text=I18n.Get("TCP port (0 automatic)", "2cb61ed85009"),AutoSize=true},port,standard));
        var channelRoutes=Button(I18n.Get("Other ways …", "be7310639181"),()=>{
            var result=LocalSendRouteChooser.EditSmb(this,engine,smbChannelRoutes,(int)(port.Value==0?445:port.Value),true);
            if(result==null)return;
            smbChannelRoutes=result;
            smbMultichannel.Checked=result.Length>0;
            channelRoutesText();
        });
        void channelRoutesText()=>smbMultichannel.Text=I18n.Get("SMB3 multichannel", "83c6c69ace47")+(smbChannelRoutes.Length>0?$" ({smbChannelRoutes.Length} {I18n.Get("Others", "501ebe421c51")}":"");
        Row(setup,2,nfs?"Export":I18n.Get("Release name", "7b63977e0385"),nfs?Bar(name,nfsVersion,nfsTls):Bar(name,security,smbMultichannel,channelRoutes));
        Row(setup,3,nfs?I18n.Get("RPC ports and access", "05bb73598abd"):I18n.Get("Duration and size", "6b203ff42e47"),nfs?
            Bar(new Label{Text="rpcbind",AutoSize=true},mapper,new Label{Text="MOUNT",AutoSize=true},mount,new Label{Text="UID",AutoSize=true},uid,
                new Label{Text="GID",AutoSize=true},gid):Bar(minutes,new Label{Text=I18n.Get("Minutes", "135cc4d303fb"),AutoSize=true},maximum,new Label{Text="MiB",AutoSize=true}));
        Row(setup,4,I18n.Get("Reception and Visibility", "b0da4eb26cab"),nfs?Bar(minutes,new Label{Text=I18n.Get("Minutes", "135cc4d303fb"),AutoSize=true},maximum,new Label{Text="MiB",AutoSize=true},
            receive,packages,discovery):Bar(receive,packages,discovery));
        Row(setup,5,I18n.Get("Receiving folders", "9840d0dec9d2"),WithButtons(directory,folder));
        var identity=Button(I18n.Get("Own TLS ID …", "3868306122cf"),()=>NfsWindow.ShowTlsIdentity(this,engine));
        if(nfs)
        {
            Row(setup,6,I18n.Get("TLS counterpart", "63c1dd2b04cd"),Bar(nfsClientPin,identity));
            Row(setup,7,I18n.Get("Sign-in", "32ddf6ae0bab"),Bar(nfsSecurity,nfsKerberosServer,nfsKerberosPrincipal));
        }
        else Row(setup,6,I18n.Get("Sign-in", "32ddf6ae0bab"),Bar(smbKerberos,smbService,smbPrincipal));
        root.Controls.Add(setup,0,0);
        Button addFile=Button(I18n.Get("Files …", "694a22f7c5b8"),ChooseFiles),addFolder=Button(I18n.Get("Folder …", "779b440cbf2e"),ChooseFolder),remove=Button(I18n.Get("Remove", "3828375a2d45"),Remove);
        var middle=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=2,RowCount=1};
        middle.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,45));middle.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,55));
        var sendGroup=new GroupBox{Text=I18n.Get("Shared files and folders", "21571a80b8a7"),Dock=DockStyle.Fill};
        var fileActions=Bar(addFile,addFolder,remove);fileActions.Dock=DockStyle.Bottom;
        sendGroup.Controls.Add(files);sendGroup.Controls.Add(fileActions);middle.Controls.Add(sendGroup,0,0);
        {
            var stageGroup=new GroupBox{Text=I18n.Get("Received files and folders", "506b394ab1a8"),Dock=DockStyle.Fill};
            staged.Columns.Add("Name",230);staged.Columns.Add("Bytes",95);staged.Columns.Add("Status",150);
            publish.Dock=DockStyle.Bottom;stageGroup.Controls.Add(staged);if(nfs)stageGroup.Controls.Add(publish);middle.Controls.Add(stageGroup,1,0);
        }
        root.Controls.Add(middle,0,1);
        var actions=Bar(start,stop);if(!nfs)actions.Controls.Add(access);actions.Controls.Add(Button(I18n.Get("History …", "5fb2f7b7bbf3"),History));root.Controls.Add(actions,0,2);
        var bottom=Grid(3);Row(bottom,0,I18n.Get("Address", "79e5cf20de0b"),address);Row(bottom,1,"Dateiangebot",WithButtons(offer,accept,decline));Row(bottom,2,"Status",status);root.Controls.Add(bottom,0,3);
        editable=[adapters,refresh,peer,port,standard,name,mapper,mount,uid,gid,minutes,maximum,security,nfsVersion,nfsTls,nfsClientPin,identity,receive,packages,discovery,folder,files,addFile,addFolder,remove,smbMultichannel,channelRoutes,smbKerberos,smbService,smbPrincipal,nfsSecurity,nfsKerberosServer,nfsKerberosPrincipal];
        nfsVersion.SelectedIndexChanged+=(_,_)=>RefreshView();
        nfsTls.CheckedChanged+=(_,_)=>RefreshView();
        nfsSecurity.SelectedIndexChanged+=(_,_)=>RefreshView();
        receive.CheckedChanged+=(_,_)=>RefreshView();
        smbKerberos.CheckedChanged+=(_,_)=>RefreshView();
        start.Click+=async(_,_)=>await Run(Start);
        stop.Click+=async(_,_)=>await Run(Stop);
        access.Click+=(_,_)=>Safe(Access);
        accept.Click+=(_,_)=>Safe(()=>Approve(true));decline.Click+=(_,_)=>Safe(()=>Approve(false));
        publish.Click+=async(_,_)=>await Publish();
        staged.SelectedIndexChanged+=(_,_)=>PublishEnabled();
        Adapters();RenderFiles();
        if(endpoint!=null)
        {
            for(int i=0;i<adapters.Items.Count;i++)if(adapters.Items[i] is AdapterChoice choice&&choice.Adapter.Id==endpoint.AdapterId&&choice.Adapter.Address==endpoint.Adapter)
            {adapters.SelectedIndex=i;break;}
            peer.Text=endpoint.Peer;
        }
        timer.Tick+=(_,_)=>RefreshView();timer.Start();RefreshView();
        FormClosed+=(_,_)=>{timer.Stop();timer.Dispose();lifetime.Cancel();lifetime.Dispose();};
    }
    private string Protocol=>nfs?"NFS":"SMB";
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
    private Button Button(string text,Action command)
    {var button=MainWindow.Button(text);button.Click+=(_,_)=>Safe(command);return button;}
    private bool Confirm(string question)=>!LocalUsers.Locked&&!LocalSessionGuard.Covered&&
        MessageBox.Show(this,question,Protocol,MessageBoxButtons.YesNo,MessageBoxIcon.Question)==DialogResult.Yes;
    private void Safe(Action action)
    {
        if(LocalUsers.Locked||LocalSessionGuard.Covered)return;
        try{action();}catch(Exception error)when(error is not OutOfMemoryException){MessageBox.Show(this,I18n.Display(error.Message),Protocol);}
    }
    private async Task Run(Func<Task> action)
    {
        if(busy||LocalUsers.Locked||LocalSessionGuard.Covered)return;busy=true;RefreshView();
        try{await action();}catch(OperationCanceledException){}
        catch(Exception error)when(error is not OutOfMemoryException){if(!IsDisposed)MessageBox.Show(this,I18n.Display(error.Message),Protocol);}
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
    private void ChooseDirectory(){using var dialog=new FolderBrowserDialog{SelectedPath=directory.Text};if(dialog.ShowDialog(this)==DialogResult.OK)directory.Text=dialog.SelectedPath;}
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
        if(dialog.ShowDialog(this)==DialogResult.OK&&items.Count+paths.Count+folders.Count<32&&!folders.Contains(dialog.SelectedPath,StringComparer.OrdinalIgnoreCase))
            folders.Add(dialog.SelectedPath);
        RenderFiles();
    }
    private void Remove()
    {
        foreach(var selected in files.SelectedItems.Cast<Selection>().ToArray())
            if(selected.Kind==0)items.Remove(selected.Value);else if(selected.Kind==1)paths.Remove(selected.Value);else folders.Remove(selected.Value);
        RenderFiles();
    }
    private async Task Start()
    {
        var adapter=(adapters.SelectedItem as AdapterChoice)?.Adapter??throw new FormatException(I18n.Get("Select a local adapter.", "acd80439d2b0"));
        if(receive.Checked&&string.IsNullOrWhiteSpace(directory.Text))throw new FormatException(I18n.Get("Select a receiving folder.", "3c72f376b55f"));
        if(nfs)
        {
            bool tls=nfsVersion.Text!="3"&&nfsTls.Checked;
            if(tls&&engine.NfsTlsIdentityStatus()==null){NfsWindow.ShowTlsIdentity(this,engine);if(engine.NfsTlsIdentityStatus()==null)return;}
            var request=new NfsShareRequest(adapter.Address,peer.Text,items.ToArray(),paths.ToArray(),folders.ToArray(),receive.Checked?directory.Text:null,
                (int)port.Value,(int)minutes.Value,(long)maximum.Value*1048576,name.Text,(int)mapper.Value,(int)mount.Value,(uint)uid.Value,(uint)gid.Value,adapter.Id,
                Discovery:discovery.Checked,Version:nfsVersion.Text,Tls:tls,ClientFingerprint:tls?nfsClientPin.Text:null,
                Kerberos:nfsSecurity.Text!="auth-sys"?new(nfsSecurity.Text,nfsKerberosServer.Text,nfsKerberosPrincipal.Text,true):null,
                PackageUploads:receive.Checked&&packages.Checked);
            var review=engine.PreviewNfsShare(request);
            if(Confirm($"NFS-Export {review.Export} {I18n.Get("For", "cd23c4c603b3")} {review.Peer} for {review.Minutes} minutes?\n"+
                $"UID {review.Uid}, GID {review.Gid}. "+
                (review.Tls?I18n.Get("TLS 1.3 is required.", "584023607709"):review.Kerberos?.Security=="krb5p"?I18n.Get("File RPC is encrypted with Kerberos.", "be273ddcf3d2"):I18n.Get("Without TLS.", "dd402d3af6c5") )+
                (review.Kerberos!=null?$"\nKerberos {review.Kerberos.Security} · {review.Kerberos.Principal} · nfs/{review.Kerberos.Server}. Windows can contact the domain service.":"\nAUTH_SYS")+
                (review.PackageUploads?("\n" + I18n.Get("Folder packs receive a common acknowledgement of receipt.", "99b0522486cf")):"")))
                await engine.StartNfsShare(request with{Confirm=true,Revision=review.Revision},lifetime.Token);
        }
        else
        {
            var request=new SmbShareRequest(adapter.Address,peer.Text,items.ToArray(),paths.ToArray(),folders.ToArray(),receive.Checked?directory.Text:null,
                (int)port.Value,(int)minutes.Value,(long)maximum.Value*1048576,name.Text,security.SelectedIndex==0,security.SelectedIndex==2,adapter.Id,
                Discovery:discovery.Checked,Multichannel:smbMultichannel.Checked,
                ChannelRoutes:smbMultichannel.Checked?smbChannelRoutes:[],
                Kerberos:smbKerberos.Checked?new(smbService.Text,smbPrincipal.Text,true):null,PackageUploads:receive.Checked&&packages.Checked);
            var review=engine.PreviewSmbShare(request);
            if(Confirm($"{I18n.Get("SMB release", "c71489e75fc0")} {review.Share} {I18n.Get("For", "cd23c4c603b3")} {review.Peer} for {review.Minutes} minutes?\n"+
                (review.RequireEncryption?I18n.Get("SMB3 encryption is required.", "9e9984491387"):I18n.Get("Session data is signed.", "31db8c97ae71"))+
                (review.Multichannel?("\n" + I18n.Get("Multichannel is allowed.", "dd178a13d525")):"")+(review.PackageUploads?("\n" + I18n.Get("Folder packs receive a common acknowledgement of receipt.", "99b0522486cf")):"")+
                (review.Kerberos!=null?$"\nWindows Kerberos for {review.Kerberos.Principal} and {review.Kerberos.Service}. Windows can contact the domain service.":"")+
                string.Concat((review.ChannelRoutes??[]).Select(route=>$"\n{route.Adapter}:{route.Port} ← {route.Peer}"))))
                await engine.StartSmbShare(request with{Confirm=true,Revision=review.Revision},lifetime.Token);
        }
    }
    private async Task Stop()
    {
        if(!Confirm(I18n.Get("Quit the selected file sharing?", "1e7b78cd4cd4")))return;
        if(nfs){var view=engine.NfsShareCurrent();if(view.Id!=null)await engine.StopNfsShare(new(view.Id,true),lifetime.Token);}
        else{var view=engine.SmbShareCurrent();if(view.Id!=null)await engine.StopSmbShare(new(view.Id,true),lifetime.Token);}
    }
    private void Access()
    {
        var status=engine.SmbShareCurrent();
        if(status.Id==null||!Confirm(I18n.Get("Show temporary access data for this private release?", "a22651ec9dd8")))return;
        var credentials=engine.SmbShareAccess(new(status.Id,true));
        using var dialog=new Form();ServicesWindow.Style(dialog,I18n.Get("SMB access", "51e21613eed7"),new Size(560,310));
        var grid=Grid(8);grid.Padding=new Padding(12);
        foreach(var pair in new(string Label,string Value)[]{("Server",credentials.Address),("TCP-Port",credentials.Port.ToString()),
            (I18n.Get("Share", "3c540fe0d6fe"),credentials.Share),(I18n.Get("Users", "80033f8258eb"),credentials.Kerberos==null?credentials.Domain+"\\"+credentials.User:credentials.User),
            (I18n.Get("Password", "a36c101570cc"),credentials.Kerberos==null?credentials.Password:"Windows-Kerberos"),("Server-ID",credentials.ServerId.ToString())}.Select((value,index)=>(value,index)))
            Row(grid,pair.index,pair.value.Label,new TextBox{Text=pair.value.Value,ReadOnly=true,Dock=DockStyle.Fill,AccessibleName=pair.value.Label});
        Row(grid,6,I18n.Get("Other ways", "9c44a0336515"),new TextBox{Text=string.Join(", ",(credentials.ChannelRoutes??[]).Select(route=>$"{route.Adapter}:{route.Port}")),
            ReadOnly=true,Dock=DockStyle.Fill,AccessibleName=I18n.Get("Further confirmed SMB connection pathways", "6db6b9957fb2")});
        Row(grid,7,I18n.Get("Kerberos service", "02418fe766ac"),new TextBox{Text=credentials.Kerberos?.Service??"",ReadOnly=true,Dock=DockStyle.Fill,
            AccessibleName=I18n.Get("Authorised Kerberos service", "5fde380521a1")});
        dialog.Controls.Add(grid);dialog.ShowDialog(this);
    }
    private void Approve(bool allow)
    {
        if(nfs)
        {
            var view=engine.NfsShareCurrent();if(view.Id!=null&&view.Offer is {} pending&&
                (!allow||pending.FolderFiles==null||PrivateFolderTransferDialog.ConfirmOffer(this,Protocol,directory.Text,pending)))
                engine.ApproveNfsShare(new(view.Id,pending.Id,pending.Revision,allow,true));
        }
        else
        {
            var view=engine.SmbShareCurrent();if(view.Id!=null&&view.Offer is {} pending&&
                (!allow||pending.FolderFiles==null||PrivateFolderTransferDialog.ConfirmOffer(this,Protocol,directory.Text,pending)))
                engine.ApproveSmbShare(new(view.Id,pending.Id,pending.Revision,allow,true));
        }
        RefreshView();
    }
    private async Task Publish()
    {
        if(!nfs||LocalUsers.Locked||LocalSessionGuard.Covered||staged.SelectedItems.Count!=1||
            staged.SelectedItems[0].Tag is not PrivateShareStaged selected||!selected.Complete)return;
        var view=engine.NfsShareCurrent();if(view.Id==null)return;
        using var dialog=new Form();ServicesWindow.Style(dialog,I18n.Get("Take over the file", "b2947a5d40ac"),new Size(520,180));
        var text=new TextBox{Text=Path.GetFileName(selected.Name),Dock=DockStyle.Top,AccessibleName=I18n.Get("File name", "9b5378efc9fc")};
        var note=new Label{Text=$"{selected.Bytes:N0} {I18n.Get("Select the bytes received fully.", "d25132280000")}",Dock=DockStyle.Top,Height=38};
        var ok=MainWindow.Button(I18n.Get("Apply", "936378b371b9"),true);ok.Dock=DockStyle.Bottom;ok.DialogResult=DialogResult.OK;
        dialog.Controls.Add(text);dialog.Controls.Add(note);dialog.Controls.Add(ok);dialog.AcceptButton=ok;
        if(dialog.ShowDialog(this)!=DialogResult.OK)return;
        await Run(async()=>{await engine.PublishNfsShare(new(view.Id,selected.Id,selected.Revision,text.Text,true),lifetime.Token);});
    }
    private void PublishEnabled()=>publish.Enabled=nfs&&!busy&&staged.SelectedItems.Count==1&&staged.SelectedItems[0].Tag is PrivateShareStaged{Complete:true};
    private void History()
    {
        using var dialog=new Form();ServicesWindow.Style(dialog,Protocol+I18n.Get("- Release history", "525fff6d3746"),new Size(790,400));
        var table=new ListView{View=View.Details,Dock=DockStyle.Fill,FullRowSelect=true,AccessibleName=I18n.Get("Release history", "aacea828cb5a")};
        table.Columns.Add(I18n.Get("Time", "74f24931f4dc"),145);table.Columns.Add(I18n.Get("File", "e9028a569297"),300);table.Columns.Add(I18n.Get("Direction", "73ea47c950ba"),100);table.Columns.Add("Bytes",95);table.Columns.Add("Status",120);
        foreach(var entry in nfs?engine.NfsShareHistory():engine.SmbShareHistory())table.Items.Add(new ListViewItem(
            [entry.Finished.ToLocalTime().ToString("g"),entry.File?.Name??entry.TreeTarget??"",entry.Direction=="receive"?I18n.Get("Receiving", "8e6e9ad4d24a"):I18n.Get("Send", "079bef4e232f"),
             entry.File?.SentBytes.ToString("N0")??entry.Files?.Sum(item=>item.SentBytes).ToString("N0")??"",entry.State]){Tag=entry});
        table.DoubleClick+=(_,_)=>
        {
            if(table.SelectedItems.Count==1&&table.SelectedItems[0].Tag is PrivateShareReceipt receipt)
                PrivateFolderTransferDialog.Receipt(dialog,Protocol,receipt.State,receipt.TreeTarget,receipt.Issue,receipt.Staging,
                    receipt.Files??(receipt.File==null?[]:[receipt.File]));
        };
        dialog.Controls.Add(table);dialog.ShowDialog(this);
    }
    internal static string Describe(SmbShareStatus view)=>view.State=="active"?
        $"{view.Files} Files · {view.Sessions} Connections · {view.Security??I18n.Get("Wait for the opposite", "382903f98947")}"+
        (view.Channels is {Length:>1} channels?$" · {channels.Count(route=>route.State=="listening")}/{channels.Length} Ways available":""):view.Issue??"Ready";
    internal static string Describe(NfsShareStatus view)=>view.State=="active"?
        $"NFS v{view.Version} · {view.Files} Files · {(view.Mounted?"Export linked":"Wait for the opposite")}"+
        (view.KerberosSecurity!=null?" · "+view.KerberosSecurity:""):view.Issue??"Ready";
    internal static string DiscoveryStatus(string? state)=>state switch
    {"restricted"=>(" " + I18n.Get("· Findable for selected counterparts", "6eb14ef187c1")),"unavailable"=>(" " + I18n.Get("· Detection not available", "0163a46b13e9")),_=>""};
    private void RefreshView()
    {
        if(IsDisposed)return;
        if(LocalUsers.Locked||LocalSessionGuard.Covered){address.Clear();offer.Clear();return;}
        try
        {
            bool active;PrivateShareOffer? pending;PrivateShareStaged[] incoming=[];PrivateSharePackage[] trees=[];
            if(nfs)
            {
                var view=engine.NfsShareCurrent();active=view.State=="active";pending=view.Offer;incoming=view.Staged??[];trees=view.Packages??[];
                address.Text=active?$"{view.Address}:{view.Export} · NFS v{view.Version} TCP {view.Port}"+
                    (view.Version=="3"?$" · rpcbind {view.MapperPort} · MOUNT {view.MountPort}":view.Tls?" · TLS "+view.ServerFingerprint:""):"";
                status.Text=Describe(view)+$" · ↑ {view.SentBytes:N0} B · ↓ {view.ReceivedBytes:N0} B"+DiscoveryStatus(view.Discovery)+(view.Issue!=null?" · "+view.Issue:"");
            }
            else
            {
                var view=engine.SmbShareCurrent();active=view.State=="active";pending=view.Offer;trees=view.Packages??[];
                address.Text=active?$"\\\\{view.Address}\\{view.Share} · TCP {view.Port}":"";
                status.Text=Describe(view)+$" · ↑ {view.SentBytes:N0} B · ↓ {view.ReceivedBytes:N0} B"+DiscoveryStatus(view.Discovery)+(view.Issue!=null?" · "+view.Issue:"");
            }
            foreach(var field in editable)field.Enabled=!active&&!busy;
            packages.Enabled=receive.Checked&&!active&&!busy;
            if(nfs)
            {
                bool direct=nfsVersion.Text!="3";
                if(direct)mapper.Enabled=mount.Enabled=false;
                nfsTls.Enabled=!active&&!busy&&direct;nfsClientPin.Enabled=!active&&!busy&&direct&&nfsTls.Checked;
                nfsKerberosServer.Enabled=nfsKerberosPrincipal.Enabled=!active&&!busy&&nfsSecurity.Text!="auth-sys";
            }
            else smbService.Enabled=smbPrincipal.Enabled=!active&&!busy&&smbKerberos.Checked;
            start.Enabled=!active&&!busy;stop.Enabled=active&&!busy;access.Enabled=!nfs&&active&&!busy;
            accept.Enabled=decline.Enabled=pending!=null&&active;
            accept.Text=pending?.FolderFiles!=null?I18n.Get("Accept folders …", "ecb908207156"):I18n.Get("Accepting the file", "b7a97b929841");
            offer.Text=pending==null?"":$"{pending.File} · {pending.Bytes:N0} B · {Math.Max(0,(int)(pending.Deadline-DateTimeOffset.UtcNow).TotalSeconds)} s"+
                (pending.FolderFiles!=null?" · "+pending.FolderFiles.Count(item=>!item.Directory)+(" " + I18n.Get("Files", "09cce161bf4c")):"");
            string[] revisions=incoming.Select(item=>item.Revision).Concat(trees.Select(tree=>tree.Path+"|"+tree.Files+"|"+tree.Bytes+"|"+tree.Complete)).ToArray();
            if(!stagedRevisions.SequenceEqual(revisions))
            {
                string? selected=staged.SelectedItems.Count==1?(staged.SelectedItems[0].Tag as PrivateShareStaged)?.Id:null;
                staged.BeginUpdate();staged.Items.Clear();
                foreach(var tree in trees)
                    staged.Items.Add(new ListViewItem([tree.Path,tree.Bytes.ToString("N0"),tree.Files+(" " + I18n.Get("Files ·", "ecc4b8a1c48d") + " ")+(tree.Complete?"Waiting":I18n.Get("Receiving", "8e6e9ad4d24a"))]){Tag=tree});
                foreach(var item in incoming)
                {
                    var row=new ListViewItem([item.Name,item.Bytes.ToString("N0"),item.Complete?I18n.Get("Takeover ready", "74e7c783755d"):"Incomplete"]){Tag=item};
                    staged.Items.Add(row);row.Selected=item.Id==selected;
                }
                staged.EndUpdate();stagedRevisions=revisions;
            }
            PublishEnabled();
        }
        catch(Exception error)when(error is not OutOfMemoryException){status.Text=I18n.Display(error.Message);}
    }
}
