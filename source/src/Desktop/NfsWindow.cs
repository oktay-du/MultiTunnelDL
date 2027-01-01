using MultiTunnelDL.Core;

internal sealed class NfsWindow:Form
{
    private sealed record AdapterChoice(LocalLinkAdapter Adapter)
    {public override string ToString()=>Adapter.Name+" · "+Adapter.Address;}
    private sealed record ProfileChoice(NfsProfileView Profile)
    {public override string ToString()=>Profile.Name+" · v"+Profile.Version+" · "+Profile.Peer+":"+Profile.Export;}
    private readonly Engine engine;
    private readonly WindowsDirectEndpoint? endpoint;
    private readonly PrivateMediaDiscovered? discovered;
    private readonly string[] items;
    private readonly ComboBox profiles=new(){DropDownStyle=ComboBoxStyle.DropDownList,Width=340,AccessibleName="NFS-Profile"};
    private readonly TextBox path=new(){Dock=DockStyle.Fill,AccessibleName=I18n.Get("NFS path in export", "fe0b75b05143")};
    private readonly TextBox directory=new(){Dock=DockStyle.Fill,ReadOnly=true,AccessibleName=I18n.Get("NFS download target", "4fddfc9b136a")};
    private readonly ListView entries=new(){Dock=DockStyle.Fill,View=View.Details,FullRowSelect=true,MultiSelect=false,AccessibleName=I18n.Get("NFS files and folders", "a63c1a75dd85")};
    private readonly Label connection=new(){Dock=DockStyle.Fill,UseMnemonic=false,AccessibleName=I18n.Get("NFS connection", "6ed9dd191225")};
    private readonly Label status=new(){Dock=DockStyle.Fill,UseMnemonic=false,AccessibleName=I18n.Get("NFS file transfer", "b32def038ae1")};
    private readonly ProgressBar progress=new(){Dock=DockStyle.Fill,Maximum=1000,AccessibleName=I18n.Get("Progress of the NCCR", "069dd788a7ef")};
    private readonly NumericUpDown treeLimit=new(){Minimum=1,Maximum=1048576,Value=1024,Width=100,AccessibleName="Ordnerlimit in MiB"};
    private readonly Button list=MainWindow.Button(I18n.Get("Open the folder …", "e7e5edd9da41"),true),up=MainWindow.Button(I18n.Get("Superior", "ad31bbccb6e3")),
        download=MainWindow.Button(I18n.Get("Download …", "76937330d357"),true),upload=MainWindow.Button(I18n.Get("Upload file …", "c97e806445f2")),
        uploadJob=MainWindow.Button(I18n.Get("Release the download …", "f8f41a5f19d9")),stop=MainWindow.Button(I18n.Get("Cancel", "f7ff1178af20"));
    private readonly Button downloadTree=MainWindow.Button(I18n.Get("Download the folder …", "247b25ade2f7")),uploadTree=MainWindow.Button(I18n.Get("Upload folders …", "496d89730b29"));
    private readonly CancellationTokenSource lifetime=new();
    private readonly System.Windows.Forms.Timer timer=new(){Interval=350};
    private bool busy;
    internal NfsWindow(Engine engine,IEnumerable<string>? selected=null,WindowsDirectEndpoint? endpoint=null,PrivateMediaDiscovered? discovered=null)
    {
        this.engine=engine;items=(selected??[]).ToArray();this.endpoint=endpoint;this.discovered=discovered;
        ServicesWindow.Style(this,"NFS",new Size(960,665));MinimumSize=new Size(620,465);FormBorderStyle=FormBorderStyle.Sizable;
        var layout=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=1,RowCount=4,Padding=new Padding(10)};
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));layout.RowStyles.Add(new RowStyle(SizeType.Percent,100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));Controls.Add(layout);
        var setup=Grid(4);Row(setup,0,"Export",Bar(profiles,Button(I18n.Get("Add …", "cb286ffb32e4"),()=>Edit(false)),Button(I18n.Get("Edit …", "92b34c61f484"),()=>Edit(true)),Button(I18n.Get("Remove …", "ffcb437988b3"),Forget),
            Button(I18n.Get("Own export …", "cc197ca7dfee"),()=>{using var window=new PrivateShareWindow(engine,true,items,endpoint);window.ShowDialog(this);})));
        Row(setup,1,I18n.Get("Folder", "33029ba1208b"),WithButtons(path,list,up));Row(setup,2,I18n.Get("Download target", "d0e439b95efd"),WithButtons(directory,Button(I18n.Get("Folder …", "779b440cbf2e"),ChooseDirectory)));
        Row(setup,3,I18n.Get("Connection", "036781f17340"),connection);connection.Height=30;layout.Controls.Add(setup,0,0);
        entries.Columns.Add("Name",350);entries.Columns.Add(I18n.Get("Type", "1b024183cb33"),90);entries.Columns.Add("Bytes",130);entries.Columns.Add(I18n.Get("Amended", "d63c93a908a9"),180);
        layout.Controls.Add(entries,0,1);layout.Controls.Add(Bar(download,upload,uploadJob,downloadTree,uploadTree,stop,Button(I18n.Get("History …", "5fb2f7b7bbf3"),History),
            new Label{Text="Ordnerlimit (MiB)",AutoSize=true},treeLimit),0,2);
        var bottom=Grid(2);Row(bottom,0,I18n.Get("Progress", "abfc3f29bb60"),progress);Row(bottom,1,"Status",status);status.Height=42;layout.Controls.Add(bottom,0,3);
        directory.Text=Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        profiles.SelectedIndexChanged+=(_,_)=>{entries.Items.Clear();var profile=(profiles.SelectedItem as ProfileChoice)?.Profile;path.Text=profile?.Root??"";
            connection.Text=profile==null?I18n.Get("Ready", "8d4d4830b4da"):"NFS v"+profile.Version+" · "+
                (profile.Security=="auth-sys"?"AUTH_SYS":profile.Security.ToUpperInvariant())+
                (profile.TlsFingerprint!=null?(profile.MutualTls?(" " + I18n.Get("· Mutual TLS", "3d597fc814c2")):" · TLS"):"")+" · "+
                (profile.AllowWrite?I18n.Get("Read and write new files", "9f05391c2edf"):I18n.Get("Only read", "bba5cbd14324"));RefreshView();};
        list.Click+=async(_,_)=>await Run(List);
        up.Click+=async(_,_)=>await Run(async()=>
        {
            var profile=SelectedProfile();string current=SmbClient.PathName(path.Text);if(current!=profile.Root)
            {path.Text=WebDavProtocol.Parent(current);await List();}
        });
        entries.DoubleClick+=async(_,_)=>await Run(async()=>
        {if(SelectedEntry() is {} entry){if(entry.Directory){path.Text=entry.Path;await List();}else Download(entry);}});
        entries.SelectedIndexChanged+=(_,_)=>RefreshView();
        download.Click+=(_,_)=>Safe(()=>{if(SelectedEntry() is {} entry)Download(entry);});
        upload.Click+=(_,_)=>Safe(Upload);uploadJob.Click+=(_,_)=>Safe(UploadJob);
        downloadTree.Click+=async(_,_)=>await Run(()=>TransferTree(false));uploadTree.Click+=async(_,_)=>await Run(()=>TransferTree(true));
        stop.Click+=(_,_)=>Safe(()=>{var view=engine.NfsCurrent();if(view.Id!=null&&Confirm(I18n.Get("Finish NFS file transfer?", "4830fc5a3b90")))engine.StopNfs(new(view.Id,true));});
        Profiles();timer.Tick+=(_,_)=>RefreshView();timer.Start();RefreshView();
        if(discovered!=null)Shown+=(_,_)=>Safe(()=>Edit(false));
        FormClosed+=(_,_)=>{timer.Stop();timer.Dispose();lifetime.Cancel();lifetime.Dispose();};
    }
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
    private Button Button(string caption,Action command)
    {var button=MainWindow.Button(caption);button.Click+=(_,_)=>Safe(command);return button;}
    private bool Confirm(string question)=>!LocalUsers.Locked&&!LocalSessionGuard.Covered&&MessageBox.Show(this,question,"NFS",MessageBoxButtons.YesNo,
        MessageBoxIcon.Question)==DialogResult.Yes;
    private void Safe(Action command)
    {
        if(LocalUsers.Locked||LocalSessionGuard.Covered)return;
        try{command();}catch(Exception error)when(error is not OutOfMemoryException){MessageBox.Show(this,I18n.Display(error.Message),"NFS");}
    }
    private async Task Run(Func<Task> command)
    {
        if(busy||LocalUsers.Locked||LocalSessionGuard.Covered)return;busy=true;RefreshView();
        try{await command();}catch(OperationCanceledException){}
        catch(Exception error)when(error is not OutOfMemoryException){if(!IsDisposed)MessageBox.Show(this,I18n.Display(error.Message),"NFS");}
        finally{busy=false;if(!IsDisposed)RefreshView();}
    }
    private void Profiles(string? selected=null)
    {
        selected??=(profiles.SelectedItem as ProfileChoice)?.Profile.Id;profiles.Items.Clear();
        foreach(var item in engine.NfsProfiles())profiles.Items.Add(new ProfileChoice(item));
        if(profiles.Items.Count>0)profiles.SelectedIndex=0;
        if(selected!=null)for(int i=0;i<profiles.Items.Count;i++)if(profiles.Items[i] is ProfileChoice choice&&choice.Profile.Id==selected)
            {profiles.SelectedIndex=i;break;}
    }
    private NfsProfileView SelectedProfile()=>(profiles.SelectedItem as ProfileChoice)?.Profile??throw new FormatException(I18n.Get("Select an NFS export.", "cb7e93e964cb"));
    private NfsEntry? SelectedEntry()=>entries.SelectedItems.Count==1?entries.SelectedItems[0].Tag as NfsEntry:null;
    private void ChooseDirectory()
    {using var dialog=new FolderBrowserDialog{SelectedPath=directory.Text};if(dialog.ShowDialog(this)==DialogResult.OK)directory.Text=dialog.SelectedPath;}
    private void Edit(bool edit)
    {
        var previous=edit?SelectedProfile():null;
        using var dialog=new Form();ServicesWindow.Style(dialog,I18n.Get("NFS connection profile", "704de4ef57a1"),new Size(880,730));
        var grid=Grid(18);grid.Padding=new Padding(10);grid.AutoScroll=true;
        var network=new ComboBox{Dock=DockStyle.Fill,DropDownStyle=ComboBoxStyle.DropDownList,AccessibleName="Heimnetzadapter"};
        foreach(var item in Engine.DeviceLinkAdapters())network.Items.Add(new AdapterChoice(item));if(network.Items.Count>0)network.SelectedIndex=0;
        for(int i=0;i<network.Items.Count;i++)if(network.Items[i] is AdapterChoice choice&&
            (previous!=null&&choice.Adapter.Id==previous.AdapterId&&choice.Adapter.Address==previous.Adapter||
             previous==null&&endpoint!=null&&choice.Adapter.Id==endpoint.AdapterId&&choice.Adapter.Address==endpoint.Adapter))
            {network.SelectedIndex=i;break;}
        TextBox Field(string label,string? value=null)=>new(){Dock=DockStyle.Fill,AccessibleName=label,Text=value??""};
        NumericUpDown Number(string label,decimal value,decimal minimum,decimal maximum)=>new()
        {AccessibleName=label,Minimum=minimum,Maximum=maximum,Value=value,Width=100};
        var name=Field(I18n.Get("Profile name", "3f5b0786ba85"),previous?.Name??discovered?.Name??"NFS");var peer=Field("NFS-Server-IP",previous?.Peer??endpoint?.Peer);
        var export=Field("NFS-Export",previous?.Export??discovered?.Path??"/");var root=Field(I18n.Get("Export folder", "7ab576127ef8"),previous?.Root);
        var mapper=Number("rpcbind-Port",previous?.MapperPort??discovered?.MapperPort??111,1,65535);var mount=Number(I18n.Get("mountd port (0 automatically)", "ca07d66f94ce"),previous?.MountPort??discovered?.MountPort??0,0,65535);
        var nfs=Number(I18n.Get("NFS port (0 automatic)", "5df83116f27b"),previous?.NfsPort??discovered?.Port??2049,0,65535);
        var uid=Number("UID",previous?.Uid??1000,0,uint.MaxValue);var gid=Number("GID",previous?.Gid??1000,0,uint.MaxValue);
        var groups=Field("Zusatzgruppen",previous==null?"":string.Join(",",previous.Groups));
        var write=new CheckBox{Text=I18n.Get("Allow the creation of new files", "5e77c6a1a061"),Checked=previous?.AllowWrite??false,AutoSize=true};
        var version=new ComboBox{DropDownStyle=ComboBoxStyle.DropDownList,Width=160,AccessibleName="NFS-Version"};
        version.Items.AddRange(["3","4.0","4.1","4.2"]);version.SelectedItem=previous?.Version??(discovered?.Mode is "4.0" or "4.1" or "4.2"?discovered.Mode:"3");
        var tls=new CheckBox{Text=I18n.Get("RPC over TLS", "3db60d23c52b"),AutoSize=true,Checked=previous?.TlsFingerprint!=null||discovered?.RequiresTls==true};
        var mutual=new CheckBox{Text=I18n.Get("Use your own certificate", "00cd9c3cc055"),AutoSize=true,Checked=previous?.MutualTls==true};
        var fingerprint=Field("SHA-256-Serverfingerabdruck",previous?.TlsFingerprint);
        var security=new ComboBox{DropDownStyle=ComboBoxStyle.DropDownList,Width=140,AccessibleName=I18n.Get("NFS authentication", "ccf9130c177a")};
        security.Items.AddRange(["auth-sys","krb5","krb5i","krb5p"]);security.SelectedItem=previous?.Security??discovered?.Security??"auth-sys";
        if(security.SelectedIndex<0)security.SelectedIndex=0;
        var kerberosServer=Field("NFS-Kerberos-Servername",previous?.KerberosServer);kerberosServer.PlaceholderText="server.example.local";
        var kerberosUser=Field(I18n.Get("Optional Windows domain user", "f5050e598569"),previous?.KerberosUser);kerberosUser.PlaceholderText=I18n.Get("Empty: current Windows login", "79dc89883561");
        var kerberosDomain=Field(I18n.Get("Kerberos domain", "b10aa8a3c0f7"),previous?.KerberosDomain);
        var kerberosPassword=Field(I18n.Get("Kerberos password", "341d7ccd6033"));kerberosPassword.UseSystemPasswordChar=true;
        kerberosPassword.PlaceholderText=previous?.HasKerberosPassword==true?I18n.Get("Stored password", "9482e26dc8d5"):I18n.Get("Optional for current Windows login", "838e52496418");
        var windowsAuth=new CheckBox{Text=I18n.Get("Allow Windows Kerberos login and domain contact", "8c5d5ca2519a"),AutoSize=true,Checked=previous?.AllowWindowsAuthentication==true};
        NfsLayoutRoute[] layoutRoutes=previous?.LayoutRoutes??[];
        var layouts=MainWindow.Button("pNFS-Datenserver …");
        var layoutCount=new Label{AutoSize=true,Text=layoutRoutes.Length+(" " + I18n.Get("Confirmed", "26bfc33c9084"))};
        var layoutWrites=new CheckBox{Text=I18n.Get("pNFS also for uploads", "e75206893809"),AutoSize=true,Checked=previous?.LayoutWrites==true};
        var layoutMode=new ComboBox{DropDownStyle=ComboBoxStyle.DropDownList,Width=92,AccessibleName="pNFS-Layouttyp"};
        layoutMode.Items.AddRange([I18n.Get("Automatic", "4c2a3993c15d"),"Dateilayout","Flexfiles"]);
        layoutMode.SelectedIndex=previous?.LayoutMode switch{"file"=>1,"flex"=>2,_=>0};
        var layoutLoose=new CheckBox{Text=I18n.Get("Flexfiles: allow loose coupling", "be614d689533"),AutoSize=true,Checked=previous?.LayoutLoose==true};
        layoutLoose.AccessibleDescription=I18n.Get("AUTH_SYS with user and group IDs provided by the metadata server, on confirmed TLS data servers.", "a277944506bf");
        var identity=Button(I18n.Get("Own TLS ID …", "3868306122cf"),()=>ShowTlsIdentity(dialog,engine));
        var probe=MainWindow.Button(I18n.Get("Check connection …", "7dd521cd4771"));var save=MainWindow.Button(I18n.Get("Save", "f6b2ff39f540"),true);
        void VersionChanged()
        {
            bool direct=version.Text!="3";mapper.Enabled=mount.Enabled=!direct;
            if(direct){mount.Value=0;if(nfs.Value==0)nfs.Value=2049;}
            tls.Enabled=direct;fingerprint.Enabled=mutual.Enabled=identity.Enabled=direct&&tls.Checked;
            bool kerberos=security.Text!="auth-sys";
            uid.Enabled=gid.Enabled=groups.Enabled=!kerberos||!direct;
            kerberosServer.Enabled=kerberosUser.Enabled=kerberosDomain.Enabled=kerberosPassword.Enabled=windowsAuth.Enabled=kerberos;
            layouts.Enabled=version.Text is ("4.1" or "4.2")&&tls.Checked;
            layoutWrites.Enabled=layouts.Enabled&&write.Checked&&layoutRoutes.Length>0;
            layoutMode.Enabled=layouts.Enabled;
            layoutLoose.Enabled=layouts.Enabled&&!kerberos&&layoutRoutes.Length>0&&layoutMode.SelectedIndex!=1;
        }
        version.SelectedIndexChanged+=(_,_)=>VersionChanged();tls.CheckedChanged+=(_,_)=>VersionChanged();
        security.SelectedIndexChanged+=(_,_)=>VersionChanged();write.CheckedChanged+=(_,_)=>VersionChanged();
        layoutMode.SelectedIndexChanged+=(_,_)=>VersionChanged();VersionChanged();
        Row(grid,0,"Name",name);Row(grid,1,"Adapter",network);Row(grid,2,"Server-IP",peer);Row(grid,3,"Export",export);
        Row(grid,4,I18n.Get("Parent folder", "af296461a45b"),root);Row(grid,5,"Version",version);Row(grid,6,"Ports",Bar(mapper,mount,nfs,probe));
        Row(grid,7,"AUTH_SYS UID / GID",Bar(uid,gid));Row(grid,8,"Zusatzgruppen",groups);Row(grid,9,I18n.Get("Letters", "69baac0f2d2d"),write);
        Row(grid,10,I18n.Get("Encryption", "cea36328be84"),Bar(tls,mutual,identity));Row(grid,11,"Serverfingerabdruck",fingerprint);
        Row(grid,12,I18n.Get("Authentication", "78e2638e875d"),Bar(security,windowsAuth));
        Row(grid,13,"Kerberos-Server",kerberosServer);
        Row(grid,14,I18n.Get("Kerberos account", "4a6655024c56"),Bar(kerberosUser,kerberosDomain));
        Row(grid,15,I18n.Get("Kerberos password", "341d7ccd6033"),kerberosPassword);
        Row(grid,16,I18n.Get("Parallel file accesses", "a02ce213133d"),Bar(layouts,layoutCount,layoutMode,layoutWrites,layoutLoose));
        Row(grid,17,"",Bar(new Label{AutoSize=true,Text=I18n.Get("krb5i checks data integrity · krb5p encrypted data.", "ed9fdde7a5c8")},save));dialog.Controls.Add(grid);
        layouts.Click+=(_,_)=> 
        {
            if(NfsLayoutRoutesWindow.Edit(dialog,engine,layoutRoutes,security.Text!="auth-sys",version.Text) is {} selected)
            {layoutRoutes=selected;layoutCount.Text=selected.Length+(" " + I18n.Get("Confirmed", "26bfc33c9084"));VersionChanged();}
        };
        LocalLinkAdapter Link()=>(network.SelectedItem as AdapterChoice)?.Adapter??throw new FormatException(I18n.Get("Select a local adapter.", "acd80439d2b0"));
        probe.Click+=async(_,_)=> 
        {
            if(!Confirm(I18n.Get("Check NFS on the selected counterpart?", "647584ca32e5")))return;
            probe.Enabled=false;
            try
            {
                var link=Link();bool useTls=version.Text!="3"&&tls.Checked;
                uint[] values=groups.Text.Split(',',StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries).Select(value=>uint.Parse(value)).ToArray();
                var result=await engine.ProbeNfs(new(link.Address,peer.Text,(int)mapper.Value,link.Id,true,version.Text,(int)nfs.Value,
                    useTls,useTls?fingerprint.Text:null,useTls&&mutual.Checked,(uint)uid.Value,(uint)gid.Value,values,TransportOnly:security.Text!="auth-sys"),lifetime.Token);
                if(!dialog.IsDisposed)
                {
                    mount.Value=result.MountPort;nfs.Value=result.NfsPort;
                    if(result.TlsFingerprint!=null&&MessageBox.Show(dialog,
                        "Serverfingerabdruck\n"+result.TlsFingerprint+("\n\n" + I18n.Get("Compared to the opposite and take over?", "5443ec49bc6c")),"NFS TLS",
                        MessageBoxButtons.YesNo,MessageBoxIcon.Question)==DialogResult.Yes)fingerprint.Text=result.TlsFingerprint;
                    if(result.ProtocolVerified)MessageBox.Show(dialog,"NFS "+result.Version+I18n.Get("-Session and root folder confirmed.", "0b7d1068a551"),"NFS");
                    else if(security.Text!="auth-sys")MessageBox.Show(dialog,I18n.Get("Kerberos registration when opening the saved profile.", "ddc4668e265a"),"NFS");
                }
            }
            catch(OperationCanceledException){}
            catch(Exception error)when(error is not OutOfMemoryException){if(!dialog.IsDisposed)MessageBox.Show(dialog,error.Message,"NFS");}
            finally{if(!dialog.IsDisposed)probe.Enabled=true;}
        };
        save.Click+=(_,_)=>Safe(()=>
        {
            var link=Link();uint[] values=groups.Text.Split(',',StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries).Select(value=>uint.Parse(value)).ToArray();
            bool useTls=version.Text!="3"&&tls.Checked;
            if(useTls&&string.IsNullOrWhiteSpace(fingerprint.Text))throw new FormatException(I18n.Get("Compare and enter server fingerprints.", "d2fb9a611edc"));
            bool kerberos=security.Text!="auth-sys";
            string message="NFS-v"+version.Text+(I18n.Get("-Export with", "2fe955e6564a") + " ")+security.Text+(" " + I18n.Get("Store?", "5a7505990d85"));
            if(kerberos)message+=("\n" + I18n.Get("Windows can contact the responsible domain server for Kerberos registration.", "e3f8180732bf"))+
                (version.Text=="3"?("\n" + I18n.Get("The numeric IDs remain for the NFSv3 mount service.", "0989471b78af")):"");
            if(!Confirm(message))return;
            var profile=engine.SaveNfsProfile(new(name.Text,link.Address,peer.Text,export.Text,root.Text,(int)mapper.Value,(int)mount.Value,(int)nfs.Value,
                (uint)uid.Value,(uint)gid.Value,values,write.Checked,previous?.Id,link.Id,true,version.Text,
                useTls?fingerprint.Text:null,useTls&&mutual.Checked,security.Text,kerberosServer.Text,kerberosUser.Text,kerberosDomain.Text,
                kerberosPassword.TextLength==0?null:kerberosPassword.Text,windowsAuth.Checked,
                layouts.Enabled?layoutRoutes:[],layoutWrites.Enabled&&layoutWrites.Checked,layoutMode.SelectedIndex switch{1=>"file",2=>"flex",_=>"auto"},
                layoutLoose.Enabled&&layoutLoose.Checked));
            Profiles(profile.Id);dialog.DialogResult=DialogResult.OK;
        });
        dialog.ShowDialog(this);kerberosPassword.Clear();
    }
    internal static void ShowTlsIdentity(IWin32Window owner,Engine engine)
    {
        var identity=engine.NfsTlsIdentityStatus();
        if(identity==null)
        {
            if(MessageBox.Show(owner,"Create your own NFS-TLS identity in the MultiTunnelDL profile?","NFS TLS",MessageBoxButtons.YesNo,
                MessageBoxIcon.Question)!=DialogResult.Yes)return;
            identity=engine.PrepareNfsTlsIdentity(new(true));
        }
        using var dialog=new Form();ServicesWindow.Style(dialog,I18n.Get("NFS TLS identity", "f56c2273a0af"),new Size(640,180));
        var fields=Grid(2);fields.Padding=new Padding(10);
        Row(fields,0,"SHA-256",new TextBox{Dock=DockStyle.Fill,ReadOnly=true,Text=identity.Fingerprint,AccessibleName=I18n.Get("Own TLS fingerprint", "81237c875619")});
        Row(fields,1,I18n.Get("Valid until", "ad350696ac38"),new Label{AutoSize=true,Text=identity.Expires.ToLocalTime().ToString("g")});
        dialog.Controls.Add(fields);dialog.ShowDialog(owner);
    }
    private void Forget()
    {var profile=SelectedProfile();if(Confirm((I18n.Get("NFS profile", "25896c2f626e") + " ")+profile.Name+(" " + I18n.Get("Remove?", "abca84ec5316")))){engine.ForgetNfsProfile(new(profile.Id,true));Profiles();}}
    private async Task List()
    {
        var profile=SelectedProfile();if(!Confirm((I18n.Get("NFS folder", "45736bf75b1f") + " ")+profile.Name+(" " + I18n.Get("Opening?", "c9e832413e9d"))))return;
        var result=await engine.ListNfs(new(profile.Id,path.Text,true),lifetime.Token);entries.Items.Clear();
        foreach(var item in result)entries.Items.Add(new ListViewItem([item.Name,item.Directory?I18n.Get("Folder", "33029ba1208b"):I18n.Get("File", "e9028a569297"),item.Directory?"":item.Bytes.ToString("N0"),
            item.Modified.ToLocalTime().ToString("g")]){Tag=item});
    }
    private void Download(NfsEntry entry)
    {
        if(entry.Directory)return;var profile=SelectedProfile();
        var request=new NfsFileRequest(profile.Id,entry.Path,directory.Text,Bytes:entry.Bytes,Modified:entry.Modified,MaximumBytes:Math.Max(1,entry.Bytes));
        var review=engine.PreviewNfs(request);if(Confirm(review.Name+" aus "+profile.Name+(" " + I18n.Get("Downloading?", "54489d3944f2"))))
            engine.StartNfs(request with{Confirm=true,Revision=review.Revision});
    }
    private string Destination(string name)=>path.Text.Length==0?name:path.Text+"/"+name;
    private void Upload()
    {
        var profile=SelectedProfile();using var dialog=new OpenFileDialog();if(dialog.ShowDialog(this)!=DialogResult.OK)return;
        StartUpload(profile,new(profile.Id,Destination(Path.GetFileName(dialog.FileName)),LocalPath:dialog.FileName,
            MaximumBytes:Math.Max(1,new FileInfo(dialog.FileName).Length)));
    }
    private void UploadJob()
    {
        var profile=SelectedProfile();using var dialog=new Form();ServicesWindow.Style(dialog,I18n.Get("Select the finished download", "a62f09fa2ad6"),new Size(700,420));
        var listView=new ListView{Dock=DockStyle.Fill,View=View.Details,FullRowSelect=true,MultiSelect=false,AccessibleName=I18n.Get("Ready downloads", "acd8b0003f39")};
        listView.Columns.Add(I18n.Get("File", "e9028a569297"),460);listView.Columns.Add("Bytes",140);
        foreach(var job in engine.Snapshot().Jobs.Where(item=>item.Status=="Finished"&&File.Exists(item.File)).Take(2000).OrderByDescending(item=>items.Contains(item.Id)))
            listView.Items.Add(new ListViewItem([Path.GetFileName(job.File),job.Bytes.ToString("N0")]){Tag=job.Id});
        var select=MainWindow.Button(I18n.Get("Select", "0bf1eddb22bf"),true);select.Dock=DockStyle.Bottom;select.DialogResult=DialogResult.OK;
        dialog.Controls.AddRange([listView,select]);dialog.AcceptButton=select;
        if(dialog.ShowDialog(this)!=DialogResult.OK||listView.SelectedItems.Count!=1)return;
        string id=(string)listView.SelectedItems[0].Tag!;var selectedJob=engine.Snapshot().Jobs.First(item=>item.Id==id);
        StartUpload(profile,new(profile.Id,Destination(Path.GetFileName(selectedJob.File)),Item:id,MaximumBytes:Math.Max(1,new FileInfo(selectedJob.File).Length)));
    }
    private void StartUpload(NfsProfileView profile,NfsFileRequest request)
    {
        var review=engine.PreviewNfs(request);if(Confirm(review.Name+(" " + I18n.Get("as a new file on", "f2779faae822") + " ")+profile.Name+(" " + I18n.Get("Put it down?", "6f921fbf49ba"))))
            engine.StartNfs(request with{Confirm=true,Revision=review.Revision});
    }
    private async Task TransferTree(bool sending)
    {
        var profile=SelectedProfile();if(sending&&!profile.AllowWrite)return;
        string remote=SmbClient.PathName(sending?path.Text:SelectedEntry() is {Directory:true} selected?selected.Path:path.Text);
        var choice=PrivateFolderTransferDialog.Choose(this,"NFS",sending,remote,remote.Split('/')[^1],directory.Text,treeLimit.Value);
        if(choice==null)return;
        if(sending)remote=SmbClient.TreeChild(remote,choice.TargetName);
        const string renameNotice="NFS RENAME can replace an empty destination directory that has been created in the meantime. The app checks the destination name immediately before publication. Use its own destination directory.";
        if(!Confirm((I18n.Get("Folder and file list on", "b66385ec8052") + " ")+profile.Name+(" " + I18n.Get("For the preview?", "66a31601e7aa"))+(sending?"\r\n"+renameNotice:"")))return;
        var request=new NfsTreeRequest(profile.Id,remote,choice.LocalDirectory,sending,sending?null:choice.TargetName,choice.MaximumBytes,
            choice.VerifyUpload,Confirm:true,ConfirmServerRename:sending);
        var review=await engine.PreviewNfsTree(request,lifetime.Token);
        if(PrivateFolderTransferDialog.Confirm(this,"NFS",profile.Name,sending,review.LocalTarget,review.RemotePath,review.TotalBytes,review.VerifyUpload,
            review.Entries.Select(item=>(item.Name,item.Directory,item.Bytes,item.Modified?.ToLocalTime().ToString("g")??"")),
            "NFS v"+review.Version+" · "+review.Security+(sending?"\r\n"+renameNotice:"")))
            await engine.StartNfsTree(request with{Revision=review.Revision},lifetime.Token);
    }
    private void History()
    {
        using var dialog=new Form();ServicesWindow.Style(dialog,I18n.Get("NFS course", "564e72f14e56"),new Size(830,420));
        var list=new ListView{Dock=DockStyle.Fill,View=View.Details,FullRowSelect=true,AccessibleName=I18n.Get("NFS transmission history", "b581ddef78c8")};
        list.Columns.Add(I18n.Get("Time", "74f24931f4dc"),140);list.Columns.Add(I18n.Get("File", "e9028a569297"),250);list.Columns.Add(I18n.Get("Peer", "6d1e0765218a"),145);list.Columns.Add(I18n.Get("Direction", "73ea47c950ba"),90);list.Columns.Add("Status",150);
        foreach(var receipt in engine.NfsHistory())list.Items.Add(new ListViewItem([receipt.Finished.ToLocalTime().ToString("g"),
            receipt.File?.Name??receipt.TreeTarget??"",receipt.Peer,receipt.Direction=="send"?I18n.Get("Send", "079bef4e232f"):I18n.Get("Receiving", "8e6e9ad4d24a"),
            receipt.State+(receipt.Files!=null?" · "+receipt.Files.Length+(" " + I18n.Get("Files", "09cce161bf4c")):"")]){Tag=receipt});
        list.DoubleClick+=(_,_)=>
        {
            if(list.SelectedItems.Count==1&&list.SelectedItems[0].Tag is NfsReceipt receipt)
                PrivateFolderTransferDialog.Receipt(dialog,"NFS",receipt.State,receipt.TreeTarget,receipt.Issue,receipt.Staging,
                    receipt.Files??(receipt.File==null?[]:[receipt.File]));
        };
        dialog.Controls.Add(list);dialog.ShowDialog(this);
    }
    internal static string Describe(NfsFileStatus view)=>view.State switch
    {"connecting"=>I18n.Get("Connection …", "d763d79afe32"),"preparing"=>I18n.Get("Prepare the folder", "6a7f84979201"),"receiving"=>(I18n.Get("Received ·", "9925a756267e") + " ")+view.Name,"sending"=>(I18n.Get("Send ·", "47d2c0335843") + " ")+view.Name,
        "verifying"=>(I18n.Get("Checking ·", "46e82eab30de") + " ")+view.Name,"publishing"=>(I18n.Get("Publishing ·", "5185d7d31fe8") + " ")+view.Name,_=>view.Issue??(view.State=="idle"?"Ready":view.State)};
    private void RefreshView()
    {
        if(IsDisposed||LocalUsers.Locked||LocalSessionGuard.Covered)return;
        try
        {
            var view=engine.NfsCurrent();bool active=view.State is "connecting" or "preparing" or "sending" or "receiving" or "verifying" or "publishing";
            var profile=(profiles.SelectedItem as ProfileChoice)?.Profile;
            list.Enabled=up.Enabled=profile!=null&&!busy;download.Enabled=profile!=null&&!active&&!busy&&SelectedEntry() is {Directory:false};
            upload.Enabled=uploadJob.Enabled=profile?.AllowWrite==true&&!active&&!busy;stop.Enabled=active;
            downloadTree.Enabled=profile!=null&&!active&&!busy;uploadTree.Enabled=profile?.AllowWrite==true&&!active&&!busy;
            status.Text=Describe(view)+(view.Tree?" · "+view.FilesCompleted+"/"+view.TotalFiles+(" " + I18n.Get("Files", "09cce161bf4c")):"")+
                (view.CurrentFile!=null?" · "+view.CurrentFile:"")+(view.Staging!=null&&!active?(" " + I18n.Get("· Intermediate folder:", "a9be112c96c6") + " ")+view.Staging:"")+(view.Layout is {} layout?
                " · "+(layout.State=="parallel-read"?"pNFS-Datenserver":layout.State=="parallel-write"?"pNFS-Schreibdatenserver":"Metadatenserver")+" · "+(layout.Sources?.Count(source=>source.Bytes>0)??0)+(" " + I18n.Get("Data source(s)", "c5815737cf7c"))+
                LayoutIoDescription(layout)+(layout.Issue!=null?" · "+layout.Issue:""):"");
            progress.Value=view.Total>0?(int)Math.Clamp(view.Bytes*1000d/view.Total.Value,0,1000):view.State is "received" or "sent"?1000:0;
        }
        catch(Exception error)when(error is not OutOfMemoryException){status.Text=I18n.Display(error.Message);}
    }
    private static string LayoutIoDescription(NfsLayoutStatus layout)
    {
        var metrics=(layout.Sources??[]).Select(source=>source.Io).OfType<NfsLayoutIo>().ToArray();
        if(metrics.Length==0)return "";
        long completed=metrics.Sum(item=>item.Completed);
        double milliseconds=completed==0?0:metrics.Sum(item=>item.CompletionMilliseconds)/completed;
        return $" · {completed:N0} confirmed RPCs · {metrics.Sum(item=>item.Failed):N0} Error"+
            (completed==0?"":$" · {milliseconds:F1} ms Ø");
    }
}
