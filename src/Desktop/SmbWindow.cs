using MultiTunnelDL.Core;

internal sealed class SmbWindow:Form
{
    private sealed record AdapterChoice(LocalLinkAdapter Adapter)
    {public override string ToString()=>Adapter.Name+" · "+Adapter.Address;}
    private sealed record ProfileChoice(SmbProfileView Profile)
    {public override string ToString()=>Profile.Name+" · "+Profile.Peer+"/"+Profile.Share;}
    private sealed record AuthenticationChoice(string Id,string Label)
    {public override string ToString()=>Label;}
    private readonly Engine engine;
    private readonly string[] items;
    private readonly WindowsDirectEndpoint? endpoint;
    private readonly PrivateMediaDiscovered? discovered;
    private readonly ComboBox profiles=new(){DropDownStyle=ComboBoxStyle.DropDownList,Width=350,AccessibleName="SMB-Freigabeprofile"};
    private readonly TextBox path=new(){Dock=DockStyle.Fill,AccessibleName=I18n.Get("SMB folder within the release", "d1c0d6c8ad14")};
    private readonly TextBox directory=new(){Dock=DockStyle.Fill,ReadOnly=true,AccessibleName=I18n.Get("SMB download target", "33f8af0cfcce")};
    private readonly ListView entries=new(){Dock=DockStyle.Fill,View=View.Details,FullRowSelect=true,MultiSelect=false,AccessibleName=I18n.Get("SMB files and folders", "14892cb6fbf9")};
    private readonly Label connection=new(){Dock=DockStyle.Fill,UseMnemonic=false,AutoEllipsis=true,AccessibleName=I18n.Get("SMB protocol and connection security", "4f923043151e")};
    private readonly Label transfer=new(){Dock=DockStyle.Fill,UseMnemonic=false,AccessibleName=I18n.Get("SMB transfer status", "d1cedfad09a2")};
    private readonly NumericUpDown maximum=new(){Minimum=1,Maximum=1048576,Value=1024,Width=100,AccessibleName=I18n.Get("File size limit in MiB", "31dc80f4e094")};
    private readonly ProgressBar progress=new(){Dock=DockStyle.Fill,Maximum=1000,AccessibleName=I18n.Get("SMB file progress", "d2503b3ef0bc")};
    private readonly Button list=MainWindow.Button(I18n.Get("Open the folder …", "e7e5edd9da41"),true),up=MainWindow.Button(I18n.Get("Superior", "ad31bbccb6e3")),
        download=MainWindow.Button(I18n.Get("Download …", "76937330d357"),true),upload=MainWindow.Button(I18n.Get("Upload file …", "c97e806445f2")),
        uploadJob=MainWindow.Button(I18n.Get("Release the download …", "f8f41a5f19d9")),stop=MainWindow.Button(I18n.Get("Cancel", "f7ff1178af20"));
    private readonly Button downloadTree=MainWindow.Button(I18n.Get("Download the folder …", "247b25ade2f7")),uploadTree=MainWindow.Button(I18n.Get("Upload folders …", "496d89730b29"));
    private readonly CancellationTokenSource lifetime=new();
    private readonly System.Windows.Forms.Timer timer=new(){Interval=350};
    private bool busy;
    internal SmbWindow(Engine engine,IEnumerable<string>? selected=null,WindowsDirectEndpoint? endpoint=null,PrivateMediaDiscovered? discovered=null)
    {
        this.engine=engine;items=(selected??[]).ToArray();this.endpoint=endpoint;this.discovered=discovered;
        ServicesWindow.Style(this,"SMB-Dateifreigaben",new Size(950,665));MinimumSize=new Size(620,470);FormBorderStyle=FormBorderStyle.Sizable;
        var root=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=1,RowCount=4,Padding=new Padding(10)};
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));root.RowStyles.Add(new RowStyle(SizeType.Percent,100));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));root.RowStyles.Add(new RowStyle(SizeType.AutoSize));Controls.Add(root);
        var setup=Grid(4);Row(setup,0,I18n.Get("Share", "3c540fe0d6fe"),Bar(profiles,Button(I18n.Get("Add …", "cb286ffb32e4"),()=>Edit(false)),
            Button(I18n.Get("Edit …", "92b34c61f484"),()=>Edit(true)),Button(I18n.Get("Remove …", "ffcb437988b3"),Forget),
            Button(I18n.Get("Several channels …", "68703e459cf2"),EditChannels),
            Button(I18n.Get("Own release …", "b266b99f3e3e"),()=>{using var window=new PrivateShareWindow(engine,false,items,endpoint);window.ShowDialog(this);})));
        var dfs=MainWindow.Button(I18n.Get("DFS targets …", "74e78ad563d7"));
        dfs.Click+=async(_,_)=>await Run(ShowDfs);
        Row(setup,1,I18n.Get("Folder", "33029ba1208b"),WithButtons(path,list,up,dfs,Button(I18n.Get("DFS forwarding …", "5c61dd0ff982"),EditDfsPolicy)));Row(setup,2,I18n.Get("Download target", "d0e439b95efd"),WithButtons(directory,Button(I18n.Get("Folder …", "779b440cbf2e"),ChooseDirectory)));
        Row(setup,3,I18n.Get("Connection", "036781f17340"),connection);connection.Height=29;root.Controls.Add(setup,0,0);
        entries.Columns.Add("Name",360);entries.Columns.Add(I18n.Get("Type", "1b024183cb33"),95);entries.Columns.Add("Bytes",135);entries.Columns.Add(I18n.Get("Amended", "d63c93a908a9"),180);
        root.Controls.Add(entries,0,1);
        root.Controls.Add(Bar(download,upload,uploadJob,downloadTree,uploadTree,stop,new Label{Text=I18n.Get("Limit for unknown size (MiB)", "22c53094a7ec"),AutoSize=true},maximum,
            Button(I18n.Get("History …", "5fb2f7b7bbf3"),History)),0,2);
        var bottom=Grid(2);Row(bottom,0,I18n.Get("Progress", "abfc3f29bb60"),progress);Row(bottom,1,"Status",transfer);transfer.Height=42;root.Controls.Add(bottom,0,3);
        directory.Text=Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        profiles.SelectedIndexChanged+=(_,_)=>{entries.Items.Clear();path.Text=(profiles.SelectedItem as ProfileChoice)?.Profile.Root??"";connection.Text=I18n.Get("Ready", "8d4d4830b4da");RefreshView();};
        list.Click+=async(_,_)=>await Run(List);
        up.Click+=async(_,_)=>await Run(async()=>
        {
            var profile=SelectedProfile();string current=SmbClient.PathName(path.Text);
            if(!current.Equals(profile.Root,StringComparison.OrdinalIgnoreCase)){path.Text=SmbClient.Parent(current);await List();}
        });
        entries.DoubleClick+=async(_,_)=>await Run(async()=>
        {
            if(SelectedEntry() is {} entry)
            {if(entry.Directory){path.Text=entry.Path;await List();}else Download(entry);}
        });
        entries.SelectedIndexChanged+=(_,_)=>RefreshView();
        download.Click+=(_,_)=>Safe(()=>{if(SelectedEntry() is {} entry)Download(entry);});
        upload.Click+=(_,_)=>Safe(Upload);uploadJob.Click+=(_,_)=>Safe(UploadJob);
        downloadTree.Click+=async(_,_)=>await Run(()=>TransferTree(false));uploadTree.Click+=async(_,_)=>await Run(()=>TransferTree(true));
        stop.Click+=(_,_)=>Safe(()=>
        {var view=engine.SmbCurrent();if(view.Id!=null && Confirm(I18n.Get("Quit SMB file transfer?", "1cb722e017dc")))engine.StopSmb(new(view.Id,true));});
        Profiles();timer.Tick+=(_,_)=>RefreshView();timer.Start();RefreshView();
        if(discovered!=null)Shown+=(_,_)=>Safe(()=>Edit(false));
        FormClosed+=(_,_)=>{timer.Stop();timer.Dispose();lifetime.Cancel();lifetime.Dispose();};
    }
    private static FlowLayoutPanel Bar(params Control[] controls)
    {var bar=new FlowLayoutPanel{Dock=DockStyle.Fill,AutoSize=true,WrapContents=true,Padding=new Padding(1)};bar.Controls.AddRange(controls);return bar;}
    private static TableLayoutPanel Grid(int rows)
    {
        var grid=new TableLayoutPanel{Dock=DockStyle.Fill,AutoSize=true,ColumnCount=2,RowCount=rows};
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,150));grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));return grid;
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
    private bool Confirm(string question)=>!LocalUsers.Locked && !LocalSessionGuard.Covered &&
        MessageBox.Show(this,question,"SMB",MessageBoxButtons.YesNo,MessageBoxIcon.Question)==DialogResult.Yes;
    private void Safe(Action action)
    {
        if(LocalUsers.Locked||LocalSessionGuard.Covered)return;
        try{action();}catch(Exception error)when(error is not OutOfMemoryException){MessageBox.Show(this,I18n.Display(error.Message),"SMB");}
    }
    private async Task Run(Func<Task> action)
    {
        if(busy||LocalUsers.Locked||LocalSessionGuard.Covered)return;busy=true;RefreshView();
        try{await action();}catch(OperationCanceledException){}
        catch(Exception error)when(error is not OutOfMemoryException){if(!IsDisposed)MessageBox.Show(this,I18n.Display(error.Message),"SMB");}
        finally{busy=false;if(!IsDisposed)RefreshView();}
    }
    private void Profiles(string? selected=null)
    {
        selected??=(profiles.SelectedItem as ProfileChoice)?.Profile.Id;profiles.Items.Clear();
        foreach(var profile in engine.SmbProfiles())profiles.Items.Add(new ProfileChoice(profile));
        if(profiles.Items.Count>0)profiles.SelectedIndex=0;
        if(selected!=null)for(int i=0;i<profiles.Items.Count;i++)
            if(profiles.Items[i] is ProfileChoice current && current.Profile.Id==selected){profiles.SelectedIndex=i;break;}
    }
    private SmbProfileView SelectedProfile()=>(profiles.SelectedItem as ProfileChoice)?.Profile??throw new FormatException(I18n.Get("Select an SMB release.", "c6c62aacd5e9"));
    private SmbEntry? SelectedEntry()=>entries.SelectedItems.Count==1?entries.SelectedItems[0].Tag as SmbEntry:null;
    private void ChooseDirectory()
    {using var dialog=new FolderBrowserDialog{SelectedPath=directory.Text};if(dialog.ShowDialog(this)==DialogResult.OK)directory.Text=dialog.SelectedPath;}
    private void Edit(bool edit,SmbDfsTarget? target=null)
    {
        var previous=edit?SelectedProfile():null;
        using var dialog=new Form();ServicesWindow.Style(dialog,I18n.Get("SMB connection profile", "59e3b33b464d"),new Size(820,575));var grid=Grid(13);grid.Padding=new Padding(10);
        var network=new ComboBox{Dock=DockStyle.Fill,DropDownStyle=ComboBoxStyle.DropDownList,AccessibleName="Heimnetzadapter"};
        foreach(var item in Engine.DeviceLinkAdapters())network.Items.Add(new AdapterChoice(item));if(network.Items.Count>0)network.SelectedIndex=0;
        for(int i=0;i<network.Items.Count;i++)if(network.Items[i] is AdapterChoice choice &&
            (previous!=null && choice.Adapter.Id==previous.AdapterId && choice.Adapter.Address==previous.Adapter ||
             previous==null && endpoint!=null && choice.Adapter.Id==endpoint.AdapterId && choice.Adapter.Address==endpoint.Adapter))
            {network.SelectedIndex=i;break;}
        TextBox Field(string label,string? value=null)=>new(){Dock=DockStyle.Fill,AccessibleName=label,Text=value??""};
        string? targetIp=target!=null&&System.Net.IPAddress.TryParse(target.Server,out var parsed)?parsed.ToString():null;
        var name=Field(I18n.Get("Profile name", "3f5b0786ba85"),previous?.Name??target?.Server??discovered?.Name??"SMB");
        var peer=Field("Server-IP",target==null?previous?.Peer??endpoint?.Peer:targetIp);
        var port=new NumericUpDown{Minimum=1,Maximum=65535,Value=target==null?(previous?.Port??discovered?.Port??445):445,Width=100,AccessibleName="SMB-TCP-Port"};
        var server=Field("Servername (optional)",previous?.Server??target?.Server);server.PlaceholderText=I18n.Get("Optional for NTLM target and release name", "f0ca13d69b2b");
        string? foundShare=discovered?.Path?.Trim('/');
        if(foundShare?.Contains('/')==true)foundShare=null;
        var share=Field(I18n.Get("Release name", "7b63977e0385"),previous?.Share??target?.Share??foundShare);var folder=Field(I18n.Get("Parent folder", "af296461a45b"),previous?.Root??target?.Path);
        var user=Field(I18n.Get("Users", "80033f8258eb"),previous?.User);var domain=Field(I18n.Get("Domain", "e204510189d0"),previous?.Domain);
        var password=Field(I18n.Get("Password", "a36c101570cc"));password.UseSystemPasswordChar=true;
        if(previous?.HasPassword==true)password.PlaceholderText=I18n.Get("Keep the stored password", "86ab14cae475");
        var authentication=new ComboBox{Width=240,DropDownStyle=ComboBoxStyle.DropDownList,AccessibleName=I18n.Get("SMB authentication", "6d40d5a83358")};
        authentication.Items.AddRange([new AuthenticationChoice("ntlm",I18n.Get("NTLMv2 · SMB account", "af37a6d85ea8")),
            new AuthenticationChoice("kerberos-account",I18n.Get("Kerberos · Domain Account", "029022aa5f39")),new AuthenticationChoice("kerberos-current",I18n.Get("Kerberos · Windows login", "499117e1bd09"))]);
        authentication.SelectedIndex=Array.FindIndex(authentication.Items.Cast<AuthenticationChoice>().ToArray(),
            item=>item.Id==(previous?.Authentication??"ntlm"));
        if(authentication.SelectedIndex<0)authentication.SelectedIndex=0;
        var windowsAuth=new CheckBox{Text=I18n.Get("Allow Windows domain registration", "94e1e676ee48"),AutoSize=true,Checked=previous?.AllowWindowsAuthentication??false};
        string AuthMode()=>((AuthenticationChoice)authentication.SelectedItem!).Id;
        void AuthFields()
        {
            bool kerberos=AuthMode()!="ntlm",current=AuthMode()=="kerberos-current";
            windowsAuth.Enabled=kerberos;if(!kerberos)windowsAuth.Checked=false;
            user.Enabled=domain.Enabled=password.Enabled=!current;
            server.PlaceholderText=kerberos?I18n.Get("Kerberos service name (domain server name)", "2fca8cff5ddc"):I18n.Get("Optional for NTLM target and release name", "f0ca13d69b2b");
        }
        authentication.SelectedIndexChanged+=(_,_)=>AuthFields();AuthFields();
        var encrypt=new CheckBox{Text=I18n.Get("Require SMB3 encryption", "0e64e35aa774"),Checked=previous?.RequireEncryption??true,AutoSize=true};
        var legacy=new CheckBox{Text=I18n.Get("Allow SMB 2.0.2 / 2.1 (signed)", "1b1e6ce852b7"),Checked=previous?.AllowLegacy??false,AutoSize=true};
        Guid? serverId=previous?.ServerId;var observed=Field("SMB-Server-ID",serverId?.ToString());observed.ReadOnly=true;
        var probe=MainWindow.Button(I18n.Get("Check the protocol …", "cd38b823f409"));var save=MainWindow.Button(I18n.Get("Save", "f6b2ff39f540"),true);
        void ResetIdentity(){serverId=null;observed.Clear();}
        peer.TextChanged+=(_,_)=>ResetIdentity();port.ValueChanged+=(_,_)=>ResetIdentity();
        Row(grid,0,I18n.Get("Profile name", "3f5b0786ba85"),name);Row(grid,1,"Adapter",network);Row(grid,2,"Server-IP",WithButtons(peer,probe));
        Row(grid,3,"Port",port);Row(grid,4,"Servername",server);Row(grid,5,I18n.Get("Share", "3c540fe0d6fe"),share);Row(grid,6,I18n.Get("Parent folder", "af296461a45b"),folder);
        Row(grid,7,I18n.Get("Users", "80033f8258eb"),WithButtons(user));Row(grid,8,I18n.Get("Domain", "e204510189d0"),domain);Row(grid,9,I18n.Get("Password", "a36c101570cc"),password);
        Row(grid,10,I18n.Get("Authentication", "78e2638e875d"),Bar(authentication,windowsAuth));
        Row(grid,11,I18n.Get("Security", "4474c7526089"),Bar(encrypt,legacy));Row(grid,12,"Server-ID",WithButtons(observed,save));
        dialog.Controls.Add(grid);
        LocalLinkAdapter Link()=>(network.SelectedItem as AdapterChoice)?.Adapter??throw new FormatException(I18n.Get("Select a local adapter.", "acd80439d2b0"));
        encrypt.CheckedChanged+=(_,_)=>{if(encrypt.Checked)legacy.Checked=false;legacy.Enabled=!encrypt.Checked;};legacy.Enabled=!encrypt.Checked;
        probe.Click+=async(_,_)=>
        {
            if(!Confirm(I18n.Get("Request SMB protocol of this individual counterpart without registration?", "34e69aa95306")))return;
            probe.Enabled=false;
            try
            {
                var link=Link();var result=await engine.ProbeSmb(new(link.Address,peer.Text,(int)port.Value,legacy.Checked,link.Id,true),lifetime.Token);
                if(!dialog.IsDisposed && MessageBox.Show(dialog,"SMB "+result.Version+(" " + I18n.Get("· Encryption", "6b9c2906b330") + " ")+(result.Encryption?I18n.Get("Available", "e5a644c90c21"):I18n.Get("Not available", "9a98b3d0d737"))+
                    ("\r\n" + I18n.Get("Multi-channel", "d00da9bc75fd") + " ")+(result.Multichannel?I18n.Get("Available", "e5a644c90c21"):I18n.Get("Not available", "9a98b3d0d737"))+
                    "\r\nServer-ID "+result.ServerId+("\r\n" + I18n.Get("Save this server ID?", "5bbfb44e9d59")),"SMB",MessageBoxButtons.YesNo,MessageBoxIcon.Question)==DialogResult.Yes)
                {serverId=result.ServerId;observed.Text=result.ServerId.ToString();}
            }
            catch(OperationCanceledException){}
            catch(Exception error)when(error is not OutOfMemoryException){if(!dialog.IsDisposed)MessageBox.Show(dialog,error.Message,"SMB");}
            finally{if(!dialog.IsDisposed)probe.Enabled=true;}
        };
        save.Click+=(_,_)=>Safe(()=>
        {
            string mode=AuthMode();bool current=mode=="kerberos-current";
            if(!Confirm(I18n.Get("Save SMB registration for this selected release?", "1898c8c36c1e")+
                (mode=="ntlm"?"":("\r\n" + I18n.Get("The Kerberos login uses the Windows domain access for the selected service name.", "9e05050f6eca")))))return;
            var link=Link();var profile=engine.SaveSmbProfile(new(name.Text,link.Address,peer.Text,share.Text,current?"":user.Text,current?"":domain.Text,
                current||password.Text.Length==0?null:password.Text,server.Text,folder.Text,(int)port.Value,encrypt.Checked,legacy.Checked,serverId,previous?.Id,link.Id,true,
                Authentication:mode,AllowWindowsAuthentication:windowsAuth.Checked));
            password.Clear();Profiles(profile.Id);dialog.DialogResult=DialogResult.OK;
        });
        dialog.ShowDialog(this);password.Clear();
    }
    private void Forget()
    {var profile=SelectedProfile();if(Confirm((I18n.Get("Stored SMB profile", "42be86495c76") + " ")+profile.Name+(" " + I18n.Get("Remove?", "abca84ec5316")))){engine.ForgetSmbProfile(new(profile.Id,true));Profiles();}}
    private async Task List()
    {
        var profile=SelectedProfile();string folder=path.Text;
        if(!Confirm((I18n.Get("SMB folder", "d9a49165cc93") + " ")+(folder.Length==0?"/":folder)+" auf "+profile.Name+(" " + I18n.Get("Opening?", "c9e832413e9d"))+DfsSummary(profile)))return;
        var result=await engine.ListSmb(new(profile.Id,folder,true),lifetime.Token);
        connection.Text="SMB "+result.Dialect+" · "+result.Security+" · "+result.Authentication+DescribeTarget(result.Targets?.LastOrDefault());entries.Items.Clear();
        foreach(var item in result.Entries)entries.Items.Add(new ListViewItem([item.Name,item.ReferralPossible?I18n.Get("DFS reference", "e02f3be7559b"):item.Directory?I18n.Get("Folder", "33029ba1208b"):I18n.Get("File", "e9028a569297"),
            item.Directory?"":item.Bytes.ToString("N0"),item.Modified?.ToLocalTime().ToString("g")??""]){Tag=item});
    }
    private static string DescribeTarget(SmbResolvedTarget? target)=>
        target==null?"":" · "+target.Server+"/"+target.Share+(target.Path.Length==0?"":"/"+target.Path)+" · "+target.Peer;
    private string DfsSummary(SmbProfileView profile)
    {
        var allowed=profile.DfsTargetProfiles??[];
        var targets=engine.SmbProfiles().Where(item=>allowed.Contains(item.Id)).ToArray();
        return targets.Length==0?"":("\r\n" + I18n.Get("Confirmed DFS target profiles", "7f1870e252e7") + "\r\n")+
            string.Join("\r\n",targets.Select(item=>item.Name+" · "+item.Peer+"/"+item.Share+"/"+item.Root));
    }
    private static string ChannelSummary(SmbProfileView profile)
    {
        var routes=profile.ChannelRoutes??[];
        return routes.Length==0?"":("\r\n" + I18n.Get("Confirmed SMB3 channels", "406ef8e34b59") + "\r\n")+
            string.Join("\r\n",routes.Select(route=>route.Adapter+" → "+route.Peer+" · Port "+route.Port));
    }
    private void EditChannels()
    {
        var profile=SelectedProfile();
        if(LocalSendRouteChooser.EditSmb(this,engine,profile) is not {} routes)return;
        var request=new SmbChannelPolicyRequest(profile.Id,routes);
        var review=engine.PreviewSmbChannels(request);
        if(!Confirm(review.Routes.Length==0?I18n.Get("Turn off additional SMB3 channels for this profile?", "dd18f37e8d0d"):
            (I18n.Get("Confirm additional channels for the same SMB session?", "e6890e3f307d") + "\r\n")+
            string.Join("\r\n",review.Routes.Select(route=>route.Adapter+" → "+route.Peer+" · Port "+route.Port))))return;
        engine.SaveSmbChannels(request with{Revision=review.Revision,Confirm=true});
        string oldPath=path.Text;Profiles(profile.Id);path.Text=oldPath;
    }
    private sealed record DfsChoice(SmbProfileView Profile)
    {
        public override string ToString()=>Profile.Name+" · "+Profile.Server+"/"+Profile.Share+"/"+Profile.Root+" · "+Profile.Peer;
    }
    private void EditDfsPolicy()
    {
        var profile=SelectedProfile();
        using var dialog=new Form();ServicesWindow.Style(dialog,I18n.Get("Automatic DFS forwarding", "ec98616b0481"),new Size(850,420));
        var available=new CheckedListBox{Dock=DockStyle.Fill,CheckOnClick=true,AccessibleName=I18n.Get("Allowed target SMB profiles", "20f089f9ac71"),HorizontalScrollbar=true};
        var current=profile.DfsTargetProfiles??[];
        foreach(var target in engine.SmbProfiles().Where(item=>item.Id!=profile.Id))
            available.Items.Add(new DfsChoice(target),current.Contains(target.Id));
        var note=new Label{Dock=DockStyle.Top,AutoSize=true,Text=I18n.Get("Only selected stored target profiles can be used via a suitable DFS reference.", "ccaae59f7670")};
        var save=MainWindow.Button(I18n.Get("Save the selection …", "41ba10e4ffe3"),true);save.Dock=DockStyle.Bottom;
        save.Click+=(_,_)=>Safe(()=>{
            string[] ids=available.CheckedItems.Cast<DfsChoice>().Select(item=>item.Profile.Id).ToArray();
            var request=new SmbDfsPolicyRequest(profile.Id,ids);var review=engine.PreviewSmbDfsPolicy(request);
            if(!Confirm(review.Targets.Length==0?I18n.Get("Turn off automatic DFS forwarding for this profile?", "26dd961149d3"):
                (I18n.Get("These DFS target profiles for", "d17a6948da9a") + " ")+profile.Name+(" " + I18n.Get("Confirming?", "522aa13e00bd") + "\r\n")+
                string.Join("\r\n",review.Targets.Select(item=>item.Name+" · "+item.Peer+"/"+item.Share+"/"+item.Root))))return;
            engine.SaveSmbDfsPolicy(request with{Revision=review.Revision,Confirm=true});
            string oldPath=path.Text;Profiles(profile.Id);path.Text=oldPath;dialog.DialogResult=DialogResult.OK;
        });
        dialog.Controls.AddRange([available,save,note]);dialog.AcceptButton=save;dialog.ShowDialog(this);
    }
    private async Task ShowDfs()
    {
        var profile=SelectedProfile();
        if(!Confirm((I18n.Get("DFS targets for this path", "794308dd34e4") + " ")+profile.Name+(" " + I18n.Get("Questioning?", "6fd0bb7765fc"))))return;
        var result=await engine.SmbDfsReferrals(new(profile.Id,path.Text,true),lifetime.Token);
        if(IsDisposed||LocalSessionGuard.Covered||LocalUsers.Locked)return;
        using var dialog=new Form();ServicesWindow.Style(dialog,I18n.Get("DFS targets", "b5acb360a81c"),new Size(850,440));
        var list=new ListView{Dock=DockStyle.Fill,View=View.Details,FullRowSelect=true,MultiSelect=false,AccessibleName="DFS-Verweisziele"};
        list.Columns.Add("Server",190);list.Columns.Add(I18n.Get("Share", "3c540fe0d6fe"),140);list.Columns.Add(I18n.Get("Path", "be2fbefc5c27"),330);list.Columns.Add(I18n.Get("Validity", "cd4ef3d72734"),110);
        foreach(var target in result.Targets)
            list.Items.Add(new ListViewItem([target.Server,target.Share,target.Path,target.TtlSeconds+" s"]){Tag=target});
        var summary=new Label{Dock=DockStyle.Top,AutoSize=true,Text=result.Targets.Length==0?I18n.Get("No appropriate file shares reported.", "f0d25b131e06"):result.Matched};
        var use=MainWindow.Button(I18n.Get("Setting up as a new profile …", "063a5ee142a2"),true);use.Dock=DockStyle.Bottom;use.Enabled=false;
        list.SelectedIndexChanged+=(_,_)=>use.Enabled=list.SelectedItems.Count==1;
        use.Click+=(_,_)=>dialog.DialogResult=DialogResult.OK;dialog.AcceptButton=use;
        dialog.Controls.AddRange([list,use,summary]);
        if(dialog.ShowDialog(this)==DialogResult.OK&&list.SelectedItems.Count==1&&list.SelectedItems[0].Tag is SmbDfsTarget selected)
            Edit(false,selected);
    }
    private void Download(SmbEntry entry)
    {
        if(entry.Directory)return;var profile=SelectedProfile();
        var request=new SmbFileRequest(profile.Id,entry.Path,directory.Text,Bytes:entry.Bytes,Modified:entry.Modified,MaximumBytes:Math.Max(1,entry.Bytes));
        var review=engine.PreviewSmb(request);
        if(Confirm(review.Name+" von "+profile.Name+(" " + I18n.Get("Downloading?", "54489d3944f2"))+DfsSummary(profile)+ChannelSummary(profile)))
            engine.StartSmb(request with{Confirm=true,Revision=review.Revision});
    }
    private string Destination(string name)=>path.Text.Length==0?name:path.Text+"/"+name;
    private void Upload()
    {
        var profile=SelectedProfile();using var dialog=new OpenFileDialog();
        if(dialog.ShowDialog(this)!=DialogResult.OK)return;
        string destination=Destination(Path.GetFileName(dialog.FileName));
        var request=new SmbFileRequest(profile.Id,destination,LocalPath:dialog.FileName,MaximumBytes:Math.Max(1,new FileInfo(dialog.FileName).Length));
        StartUpload(profile,request);
    }
    private void UploadJob()
    {
        var profile=SelectedProfile();
        using var dialog=new Form();ServicesWindow.Style(dialog,I18n.Get("Select the finished download", "a62f09fa2ad6"),new Size(700,435));
        var listView=new ListView{Dock=DockStyle.Fill,View=View.Details,FullRowSelect=true,MultiSelect=false,AccessibleName=I18n.Get("Ready downloads", "acd8b0003f39")};
        listView.Columns.Add(I18n.Get("File", "e9028a569297"),460);listView.Columns.Add("Bytes",140);
        foreach(var job in engine.Snapshot().Jobs.Where(item=>item.Status=="Finished" && File.Exists(item.File)).Take(2000)
            .OrderByDescending(item=>items.Contains(item.Id)))
            listView.Items.Add(new ListViewItem([Path.GetFileName(job.File),job.Bytes.ToString("N0")]){Tag=job.Id});
        var apply=MainWindow.Button(I18n.Get("Select", "0bf1eddb22bf"),true);apply.Dock=DockStyle.Bottom;apply.DialogResult=DialogResult.OK;
        dialog.Controls.AddRange([listView,apply]);dialog.AcceptButton=apply;
        if(dialog.ShowDialog(this)!=DialogResult.OK || listView.SelectedItems.Count!=1)return;
        string id=(string)listView.SelectedItems[0].Tag!;var selected=engine.Snapshot().Jobs.First(item=>item.Id==id);
        StartUpload(profile,new(profile.Id,Destination(Path.GetFileName(selected.File)),Item:id,MaximumBytes:Math.Max(1,new FileInfo(selected.File).Length)));
    }
    private void StartUpload(SmbProfileView profile,SmbFileRequest request)
    {
        var review=engine.PreviewSmb(request);
        if(Confirm(review.Name+(" " + I18n.Get("as a new file on", "f2779faae822") + " ")+profile.Name+(" " + I18n.Get("Put it down?", "6f921fbf49ba"))+DfsSummary(profile)+ChannelSummary(profile)))
            engine.StartSmb(request with{Confirm=true,Revision=review.Revision});
    }
    private async Task TransferTree(bool sending)
    {
        var profile=SelectedProfile();string remote=sending?path.Text:SelectedEntry() is {Directory:true} selected?selected.Path:path.Text;
        remote=SmbClient.PathName(remote);
        var choice=PrivateFolderTransferDialog.Choose(this,"SMB",sending,remote,remote==""?profile.Share:remote.Split('/')[^1],directory.Text,maximum.Value);
        if(choice==null)return;
        if(sending)remote=SmbClient.TreeChild(remote,choice.TargetName);
        if(!Confirm((I18n.Get("Folder and file list on", "b66385ec8052") + " ")+profile.Name+(" " + I18n.Get("Get the SMB preview?", "f09bb60d412c"))+DfsSummary(profile)+ChannelSummary(profile)))return;
        var request=new SmbTreeRequest(profile.Id,remote,choice.LocalDirectory,sending,sending?null:choice.TargetName,choice.MaximumBytes,
            choice.VerifyUpload,Confirm:true);
        var review=await engine.PreviewSmbTree(request,lifetime.Token);
        if(PrivateFolderTransferDialog.Confirm(this,"SMB",profile.Name,sending,review.LocalTarget,review.RemotePath,review.TotalBytes,review.VerifyUpload,
            review.Entries.Select(entry=>(entry.Name,entry.Directory,entry.Bytes,entry.Modified?.ToLocalTime().ToString("g")??"")),
            I18n.Get("Actual objective", "58e5c7287e22")+DescribeTarget(review.Target)+" · SMB "+review.Dialect+" · "+review.Security))
            await engine.StartSmbTree(request with{Revision=review.Revision},lifetime.Token);
    }
    private void History()
    {
        using var dialog=new Form();ServicesWindow.Style(dialog,I18n.Get("SMB history", "7eaf3994e548"),new Size(850,450));
        var list=new ListView{Dock=DockStyle.Fill,View=View.Details,FullRowSelect=true,AccessibleName=I18n.Get("SMB transmission history", "936714aa4c5d")};
        list.Columns.Add(I18n.Get("Time", "74f24931f4dc"),140);list.Columns.Add(I18n.Get("File", "e9028a569297"),250);list.Columns.Add(I18n.Get("Peer", "6d1e0765218a"),160);list.Columns.Add("SMB",100);list.Columns.Add("Status",150);
        list.Columns.Add(I18n.Get("Data per channel", "031cab67a207"),300);
        foreach(var receipt in engine.SmbHistory())list.Items.Add(new ListViewItem([receipt.Finished.ToLocalTime().ToString("g"),receipt.File?.Name??receipt.TreeTarget??"",
            receipt.Peer,(receipt.Dialect??"")+" "+receipt.Authentication,receipt.State+(receipt.Files!=null?" · "+receipt.Files.Length+(" " + I18n.Get("Files", "09cce161bf4c")):""),
            string.Join(" · ",(receipt.Channels??[]).Select(channel=>channel.Route.Peer+" "+TheaterMediaOptionsWindow.Bytes(channel.Bytes)))]){Tag=receipt});
        list.DoubleClick+=(_,_)=>
        {
            if(list.SelectedItems.Count==1&&list.SelectedItems[0].Tag is SmbReceipt receipt)
                PrivateFolderTransferDialog.Receipt(dialog,"SMB",receipt.State,receipt.TreeTarget,receipt.Issue,receipt.Staging,
                    receipt.Files??(receipt.File==null?[]:[receipt.File]));
        };
        dialog.Controls.Add(list);dialog.ShowDialog(this);
    }
    internal static string Describe(SmbFileStatus view)=>view.State switch
    {
        "connecting"=>I18n.Get("Connection …", "d763d79afe32"),"preparing"=>I18n.Get("Prepare the folder", "6a7f84979201"),"receiving"=>(I18n.Get("Received ·", "9925a756267e") + " ")+view.Name,"sending"=>(I18n.Get("Send ·", "47d2c0335843") + " ")+view.Name,
        "verifying"=>(I18n.Get("Checking ·", "46e82eab30de") + " ")+view.Name,"publishing"=>(I18n.Get("Publishing ·", "5185d7d31fe8") + " ")+view.Name,_=>view.Issue??(view.State=="idle"?"Ready":view.State)
    };
    private void RefreshView()
    {
        if(IsDisposed||LocalUsers.Locked||LocalSessionGuard.Covered)return;
        try
        {
            var view=engine.SmbCurrent();bool active=view.State is "connecting" or "preparing" or "sending" or "receiving" or "verifying" or "publishing",selected=profiles.SelectedItem!=null;
            list.Enabled=up.Enabled=selected&&!busy;download.Enabled=selected&&!active&&!busy&&SelectedEntry() is {Directory:false};
            upload.Enabled=uploadJob.Enabled=selected&&!active&&!busy;stop.Enabled=active;
            downloadTree.Enabled=uploadTree.Enabled=selected&&!active&&!busy;
            var channels=view.Channels??[];
            transfer.Text=Describe(view)+(view.Tree?" · "+view.FilesCompleted+"/"+view.TotalFiles+(" " + I18n.Get("Files", "09cce161bf4c")):"")+
                (view.CurrentFile!=null?" · "+view.CurrentFile:"")+(view.Staging!=null&&!active?(" " + I18n.Get("· Intermediate folder:", "a9be112c96c6") + " ")+view.Staging:"")+
                (channels.Length>1?" · "+string.Join(" · ",channels.Select(channel=>
                channel.Route.Peer+" "+TheaterMediaOptionsWindow.Bytes(channel.Bytes)+(channel.Issue==null?"":" ("+channel.State+")"))):"");
            if(view.Dialect!=null && active)connection.Text="SMB "+view.Dialect+" · "+view.Security+" · "+view.Authentication+DescribeTarget(view.Target)+
                (channels.Length>1?" · "+channels.Count(channel=>channel.State=="connected")+(" " + I18n.Get("Channels", "d459d5e6a2b8")):"");
            progress.Value=view.Total>0?(int)Math.Clamp(view.Bytes*1000d/view.Total.Value,0,1000):view.State is "received" or "sent"?1000:0;
        }
        catch(Exception error)when(error is not OutOfMemoryException){transfer.Text=I18n.Display(error.Message);}
    }
}
