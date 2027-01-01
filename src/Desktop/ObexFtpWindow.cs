using MultiTunnelDL.Core;

internal sealed class ObexFtpWindow:Form
{
    private sealed record ProfileChoice(ObexFtpProfileView Profile)
    {public override string ToString()=>Profile.Name+" · "+Profile.Peer;}
    private readonly Engine engine;
    private readonly string? suggestedPeer;
    private readonly ComboBox profiles=new(){DropDownStyle=ComboBoxStyle.DropDownList,Width=260,AccessibleName=I18n.Get("Bluetooth File Server Profile", "ac9d2d646759")};
    private readonly TextBox pathText=new(){Dock=DockStyle.Top,ReadOnly=true,AccessibleName=I18n.Get("Bluetooth folder path", "cea0768ccac9")};
    private readonly ListView list=new(){Dock=DockStyle.Fill,View=View.Details,FullRowSelect=true,HideSelection=false,MultiSelect=false,AccessibleName=I18n.Get("Bluetooth files and folders", "61426ff7bea0")};
    private readonly CheckBox directPut=new(){Text=I18n.Get("Upload directly (server may replace existing destination)", "220bccb50c05"),AutoSize=true};
    private readonly Label status=new(){AutoSize=true,UseMnemonic=false,AccessibleName="Bluetooth-Dateiserver-Status"};
    private readonly ProgressBar progress=new(){Dock=DockStyle.Bottom,Maximum=1000,AccessibleName=I18n.Get("Bluetooth file progression", "b32a7836f20f")};
    private readonly NumericUpDown maximum=new(){Minimum=1,Maximum=4095,Value=1024,Width=85,AccessibleName="Dateilimit in MiB"};
    private readonly NumericUpDown folderMaximum=new(){Minimum=1,Maximum=1048576,Value=4096,Width=90,AccessibleName="Paketlimit in MiB"};
    private readonly Button up=MainWindow.Button(I18n.Get("Higher level folder", "7537a939fd71")),reload=MainWindow.Button("Laden",true),open=MainWindow.Button(I18n.Get("Open", "bc385a30b537")),
        download=MainWindow.Button(I18n.Get("Download", "b3025b16bfa6")),upload=MainWindow.Button(I18n.Get("Uploading", "6638ef84fb9e")),mkdir=MainWindow.Button(I18n.Get("New folders", "8db66921d50b")),
        rename=MainWindow.Button(I18n.Get("Rename", "83e07ed1f359")),copy=MainWindow.Button(I18n.Get("Copy", "472050b730a6")),delete=MainWindow.Button(I18n.Get("Delete", "6c2d352161df")),stop=MainWindow.Button(I18n.Get("Stop", "39ff84785ea9"));
    private readonly Button downloadFolder=MainWindow.Button(I18n.Get("Download folders", "d61f31f73a62")),uploadFolder=MainWindow.Button(I18n.Get("Upload folders", "7e0649d60fc1"));
    private readonly CancellationTokenSource lifetime=new();
    private readonly System.Windows.Forms.Timer timer=new(){Interval=300};
    private ObexFtpDirectory? page;
    private string[] path=[];
    private string? active;
    private bool busy,loadingProfiles;
    internal ObexFtpWindow(Engine engine,string? peer=null)
    {
        this.engine=engine;suggestedPeer=peer;
        ServicesWindow.Style(this,"Bluetooth-Dateiserver · OBEX FTP",new Size(970,610));MinimumSize=new Size(620,440);
        var toolbar=new FlowLayoutPanel{Dock=DockStyle.Top,AutoSize=true,WrapContents=true};
        Button add=MainWindow.Button(I18n.Get("Adding a profile", "dbdc8d1addd1")),edit=MainWindow.Button(I18n.Get("Edit", "84e45ee73411")),forget=MainWindow.Button(I18n.Get("Remove", "3828375a2d45"));
        var share=MainWindow.Button(I18n.Get("Release folders …", "320fd3facf78"));
        share.Click+=(_,_)=>{using var window=new ObexFtpShareWindow(engine,Current?.Peer??suggestedPeer);window.ShowDialog(this);};
        toolbar.Controls.AddRange([profiles,add,edit,forget,reload,up,share]);
        foreach(var (title,size) in new[]{("Name",330),("Art",100),(I18n.Get("Size", "aedc3f80989a"),100),(I18n.Get("Amended", "d63c93a908a9"),150),(I18n.Get("Rights", "37fdcbecc076"),100),(I18n.Get("File type", "6f1810fe7d81"),130)})list.Columns.Add(title,size);
        var actions=new FlowLayoutPanel{Dock=DockStyle.Bottom,AutoSize=true,WrapContents=true};
        actions.Controls.AddRange([open,download,upload,mkdir,rename,copy,delete,maximum,new Label{Text=I18n.Get("File MiB", "93d551c0c7be"),AutoSize=true},directPut,
            downloadFolder,uploadFolder,folderMaximum,new Label{Text=I18n.Get("Parcel MiB", "ff281938f4f3"),AutoSize=true},stop,status]);
        Controls.AddRange([list,actions,progress,pathText,toolbar]);
        reload.Click+=async(_,_)=>await Run(()=>Browse(path));
        up.Click+=async(_,_)=>{if(path.Length>0)await Run(()=>Browse(path[..^1]));};
        add.Click+=(_,_)=>Edit(null);edit.Click+=(_,_)=>{if(Current!=null)Edit(Current);};
        forget.Click+=(_,_)=>{if(Current is {} selected&&Confirm(I18n.Get("Remove Bluetooth File Server Profile?", "be882f86d56c")))
            {engine.ForgetObexFtp(new(selected.Id,true));Profiles();}};
        profiles.SelectedIndexChanged+=(_,_)=>{if(!loadingProfiles){path=[];page=null;list.Items.Clear();pathText.Text="/";Buttons();}};
        list.SelectedIndexChanged+=(_,_)=>Buttons();
        list.DoubleClick+=async(_,_)=>await Open();
        open.Click+=async(_,_)=>await Open();download.Click+=(_,_)=>Download();
        upload.Click+=(_,_)=>Upload();mkdir.Click+=(_,_)=>Manage("mkdir");rename.Click+=(_,_)=>Manage("rename");copy.Click+=(_,_)=>Manage("copy");delete.Click+=(_,_)=>Manage("delete");
        downloadFolder.Click+=async(_,_)=>await Run(()=>FolderTransfer(false));
        uploadFolder.Click+=async(_,_)=>await Run(()=>FolderTransfer(true));
        stop.Click+=(_,_)=>{if(active!=null&&Confirm(I18n.Get("Stop the active Bluetooth file action?", "de4c421c73bb")))engine.StopObexFtp(new(active,true));};
        Profiles();if(peer!=null&&profiles.Items.Count==0)status.Text=(I18n.Get("A profile for", "85f2184ddc8a") + " ")+peer+(" " + I18n.Get("add.", "baeed5708414"));
        timer.Tick+=async(_,_)=>await RefreshStatus();timer.Start();
        FormClosing+=(_,_)=>{lifetime.Cancel();if(active!=null)try{engine.StopObexFtp(new(active,true));}catch(Exception error)when(error is IOException or InvalidOperationException){}};
        FormClosed+=(_,_)=>{timer.Stop();timer.Dispose();lifetime.Dispose();};
    }
    private ObexFtpProfileView? Current=>(profiles.SelectedItem as ProfileChoice)?.Profile;
    private ObexFtpRow? Selected()=>list.SelectedItems.Count==1?list.SelectedItems[0].Tag as ObexFtpRow:null;
    private bool Unlocked()=>!LocalUsers.Locked&&!LocalSessionGuard.Covered;
    private bool Confirm(string text)=>MessageBox.Show(this,text,"Bluetooth-Dateiserver",MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)==DialogResult.Yes;
    private void Profiles(string? selected=null)
    {
        if(IsDisposed)return;
        loadingProfiles=true;profiles.Items.Clear();
        foreach(var profile in engine.ObexFtpProfiles())profiles.Items.Add(new ProfileChoice(profile));
        int index=profiles.Items.Cast<ProfileChoice>().ToList().FindIndex(item=>selected!=null?item.Profile.Id==selected:item.Profile.Peer==suggestedPeer);
        if(profiles.Items.Count>0)profiles.SelectedIndex=Math.Max(0,index);
        loadingProfiles=false;path=[];page=null;list.Items.Clear();pathText.Text="/";Buttons();
    }
    private void Edit(ObexFtpProfileView? previous)
    {
        if(!Unlocked()||busy||active!=null)return;
        try
        {
            using var dialog=new Form();ServicesWindow.Style(dialog,I18n.Get("Bluetooth File Server Profile", "ac9d2d646759"),new Size(510,285));
            var grid=new TableLayoutPanel{Dock=DockStyle.Fill,Padding=new Padding(12),ColumnCount=2,RowCount=6};
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,155));grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
            var name=new TextBox{Dock=DockStyle.Fill,Text=previous?.Name??"",MaxLength=80,AccessibleName=I18n.Get("Profile name", "3f5b0786ba85")};
            var peer=new TextBox{Dock=DockStyle.Fill,Text=previous?.Peer??suggestedPeer??"",MaxLength=32,AccessibleName=I18n.Get("Bluetooth address", "a77fb62442d9")};
            var user=new TextBox{Dock=DockStyle.Fill,Text=previous?.User??"",MaxLength=20,AccessibleName=I18n.Get("OBEX username", "45e7bdc8153f")};
            var password=new TextBox{Dock=DockStyle.Fill,UseSystemPasswordChar=true,MaxLength=512,PlaceholderText=previous?.HasPassword==true?I18n.Get("Saved", "5e2338e21142"):"Optional",
                AccessibleName=I18n.Get("Optional OBEX password", "ea118a3fb6ad")};
            var authenticated=new CheckBox{Text=I18n.Get("Authenticated Bluetooth encryption", "ba0591ded172"),Checked=previous?.Authenticated??true,AutoSize=true};
            var clear=new CheckBox{Text=I18n.Get("Remove the stored password", "b69b67358ccc"),AutoSize=true,Enabled=previous?.HasPassword==true};
            void Row(int index,string label,Control field){grid.Controls.Add(new Label{Text=label,AutoSize=true,Anchor=AnchorStyles.Left},0,index);grid.Controls.Add(field,1,index);}
            Row(0,"Name",name);Row(1,I18n.Get("Bluetooth address", "a77fb62442d9"),peer);Row(2,I18n.Get("OBEX users", "d7b4ba909e52"),user);Row(3,I18n.Get("OBEX password", "c22fa36dbca3"),password);
            var options=new FlowLayoutPanel{Dock=DockStyle.Fill,AutoSize=true};options.Controls.AddRange([authenticated,clear]);grid.Controls.Add(options,0,4);grid.SetColumnSpan(options,2);
            var save=MainWindow.Button(I18n.Get("Save", "f6b2ff39f540"),true);save.DialogResult=DialogResult.OK;
            var cancel=MainWindow.Button(I18n.Get("Cancel", "f7ff1178af20"));cancel.DialogResult=DialogResult.Cancel;
            var bar=new FlowLayoutPanel{Dock=DockStyle.Fill,AutoSize=true};bar.Controls.AddRange([save,cancel]);grid.Controls.Add(bar,0,5);grid.SetColumnSpan(bar,2);
            dialog.Controls.Add(grid);dialog.AcceptButton=save;dialog.CancelButton=cancel;
            if(dialog.ShowDialog(this)!=DialogResult.OK)return;
            if(!Confirm((I18n.Get("The profile for", "169e0b8771ac") + " ")+peer.Text+(" " + I18n.Get("Store?", "5a7505990d85"))+(!authenticated.Checked?("\n" + I18n.Get("Allow Bluetooth encryption without authenticated identity.", "3cef65f7cbe0")):"")))return;
            var result=engine.SaveObexFtp(new(name.Text,peer.Text,authenticated.Checked,user.Text,clear.Checked?"":password.TextLength==0?null:password.Text,previous?.Id,true));
            Profiles(result.Id);
        }
        catch(Exception error)when(error is not OutOfMemoryException){status.Text=I18n.Display(error.Message);}
    }
    private async Task Run(Func<Task> action)
    {
        if(busy||active!=null||IsDisposed||!Unlocked())return;busy=true;Buttons();
        try{await action();}
        catch(Exception error)when(error is not OutOfMemoryException){if(!IsDisposed)status.Text=I18n.Display(error.Message);}
        finally{busy=false;if(!IsDisposed)Buttons();}
    }
    private async Task Browse(string[] target)
    {
        if(Current is not {} profile)return;
        status.Text=I18n.Get("Bluetooth folder is loaded …", "69038a1e23c7");
        var view=await engine.BrowseObexFtp(new(profile.Id,target,true),lifetime.Token);
        if(IsDisposed||!Unlocked())return;
        page=view;path=view.Path;pathText.Text="/"+string.Join('/',path);
        list.BeginUpdate();
        try
        {
            list.Items.Clear();
            foreach(var row in view.Items)list.Items.Add(new ListViewItem([row.Name,row.Directory?I18n.Get("Folder", "33029ba1208b"):I18n.Get("File", "e9028a569297"),
                row.Bytes is long bytes?bytes.ToString("N0"):"",row.Modified??"",row.Permissions??"",row.Mime??""]){Tag=row});
        }
        finally{list.EndUpdate();}
        status.Text=view.Items.Length+(" " + I18n.Get("Entries", "b46a6b65c674"));
    }
    private Task Open()
    {
        if(Selected() is not {} row)return Task.CompletedTask;
        if(row.Directory)return Run(()=>Browse([..path,row.Name]));
        Download();return Task.CompletedTask;
    }
    private void Buttons()
    {
        bool ready=!busy&&active==null&&page!=null&&Unlocked();var row=Selected();
        profiles.Enabled=!busy&&active==null;reload.Enabled=profiles.Enabled&&Current!=null;up.Enabled=reload.Enabled&&path.Length>0;
        open.Enabled=ready&&row!=null;download.Enabled=ready&&row is {Directory:false};
        downloadFolder.Enabled=ready&&row is {Directory:true};uploadFolder.Enabled=ready;folderMaximum.Enabled=ready;
        rename.Enabled=copy.Enabled=delete.Enabled=ready&&row!=null;upload.Enabled=mkdir.Enabled=ready;
        directPut.Enabled=ready;maximum.Enabled=ready;stop.Enabled=active!=null;
    }
    private void Begin(ObexFtpActionRequest request,string confirmation)
    {
        if(busy||active!=null||!Unlocked()||!Confirm(confirmation))return;
        try
        {
            var result=engine.StartObexFtp(request with{Confirm=true});active=result.Id;page=null;Buttons();
        }
        catch(Exception error)when(error is not OutOfMemoryException){status.Text=I18n.Display(error.Message);}
    }
    private long Maximum=>(long)maximum.Value*1024*1024;
    private void Download()
    {
        if(page==null||Selected() is not {Directory:false} row)return;
        using var choose=new FolderBrowserDialog{SelectedPath=Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)};
        if(choose.ShowDialog(this)!=DialogResult.OK)return;
        Begin(new(page.Profile,page.Revision,"download",row.Name,Directory:choose.SelectedPath,MaximumBytes:Maximum),
            "„"+row.Name+I18n.Get("“Download to the selected folder?”", "b655f6016058"));
    }
    private void Upload()
    {
        if(page==null)return;
        using var choose=new OpenFileDialog{CheckFileExists=true};
        if(choose.ShowDialog(this)!=DialogResult.OK)return;
        string name=Path.GetFileName(choose.FileName);
        Begin(new(page.Profile,page.Revision,"upload",name,LocalPath:choose.FileName,MaximumBytes:Maximum,DirectPut:directPut.Checked),
            "„"+name+I18n.Get("“ Upload to the selected Bluetooth folder?”", "a9df9e2398ba")+
            (directPut.Checked?("\n" + I18n.Get("The server may replace an existing target file.", "4db7327b34a8")):("\n" + I18n.Get("Upload the file first under a temporary name, check it and rename it.", "464cd9a3c477"))));
    }
    private void Manage(string action)
    {
        if(page==null)return;
        var row=Selected();if(action!="mkdir"&&row==null)return;
        string? name=action=="mkdir"?DeviceSharingWindow.AskText(this,I18n.Get("Name of the new folder", "75a0a3ac858d")):row!.Name;
        if(string.IsNullOrWhiteSpace(name))return;
        string? target=action is "rename" or "copy"?DeviceSharingWindow.AskText(this,I18n.Get("New object name", "671d00572262")):null;
        if(action is "rename" or "copy"&&string.IsNullOrWhiteSpace(target))return;
        string label=action switch{"mkdir"=>I18n.Get("Create a folder", "87d38b96ede7"),"rename"=>I18n.Get("Rename", "83e07ed1f359"),"copy"=>I18n.Get("Copy", "472050b730a6"),_=>I18n.Get("Delete", "6c2d352161df")};
        Begin(new(page.Profile,page.Revision,action,name,target,MaximumBytes:Maximum),
            label+" · „"+name+"“"+(target==null?"":" → „"+target+"“")+"?");
    }
    private async Task FolderTransfer(bool sending)
    {
        if(page==null||!Unlocked())return;
        using var choose=new FolderBrowserDialog{Description=sending?I18n.Get("Select local source folder", "9cf33ab2dcc6"):I18n.Get("Select local reception folder", "f1bb5b2aea06")};
        if(choose.ShowDialog(this)!=DialogResult.OK)return;
        string[] remote;
        if(sending)
        {
            string? name=DeviceSharingWindow.AskText(this,I18n.Get("Name of the new Bluetooth destination folder", "22a247a7ab00"));
            if(string.IsNullOrWhiteSpace(name))return;
            remote=[..page.Path,name];
            if(!Confirm((I18n.Get("Check the files in the selected folder beforehand and prepare a new Bluetooth destination folder?", "1eb0bb39e003") + "\n")+
                I18n.Get("The counterpart must support the publication of a temporary folder by renaming.", "64f917e595c8")))return;
        }
        else
        {
            if(Selected() is not {Directory:true} row)return;
            remote=[..page.Path,row.Name];
            if(!Confirm(I18n.Get("Check the full folder structure on the Bluetooth file server?", "9bb39f6ed6f7")))return;
        }
        var request=new ObexFtpTreeRequest(page.Profile,remote,choose.SelectedPath,sending,
            MaximumBytes:(long)folderMaximum.Value*1048576,VerifyUpload:true,ConfirmServerRename:sending,Confirm:true);
        status.Text=I18n.Get("Folder structure is checked …", "f38b7da79d4d");
        var review=await engine.PreviewObexFtpTree(request,lifetime.Token);
        if(IsDisposed||!Unlocked())return;
        using var dialog=new Form();ServicesWindow.Style(dialog,I18n.Get("Check Bluetooth folder transfer", "2465ea692bc4"),new Size(760,480));
        var title=new Label{Dock=DockStyle.Top,AutoSize=true,UseMnemonic=false,Text=
            $"{review.Entries.Count(entry=>!entry.Directory)} {I18n.Get("Files ·", "ecc4b8a1c48d")} {review.TotalBytes:N0} Bytes\r\n{review.Target}"};
        var entries=new ListView{Dock=DockStyle.Fill,View=View.Details,FullRowSelect=true,AccessibleName=I18n.Get("Checked Bluetooth package files", "69281dfae2a1")};
        entries.Columns.Add(I18n.Get("Relative name", "f16e6752d8e0"),390);entries.Columns.Add(I18n.Get("Size", "aedc3f80989a"),120);entries.Columns.Add(I18n.Get("Amended", "d63c93a908a9"),170);
        foreach(var item in review.Entries)entries.Items.Add(new ListViewItem([item.Name==""?"/":item.Name,
            item.Directory?I18n.Get("Folder", "33029ba1208b"):item.Bytes.ToString("N0"),item.Modified??""]));
        var send=MainWindow.Button(sending?I18n.Get("Uploading", "6638ef84fb9e"):I18n.Get("Download", "b3025b16bfa6"),true);send.DialogResult=DialogResult.OK;
        var cancel=MainWindow.Button(I18n.Get("Cancel", "f7ff1178af20"));cancel.DialogResult=DialogResult.Cancel;
        var buttons=new FlowLayoutPanel{Dock=DockStyle.Bottom,AutoSize=true};buttons.Controls.AddRange([send,cancel]);
        dialog.Controls.AddRange([entries,buttons,title]);dialog.AcceptButton=send;dialog.CancelButton=cancel;
        if(dialog.ShowDialog(this)!=DialogResult.OK||!Unlocked())return;
        var result=await engine.StartObexFtpTree(request with{Revision=review.Revision},lifetime.Token);
        active=result.Id;page=null;Buttons();
    }
    private async Task RefreshStatus()
    {
        if(IsDisposed||!Unlocked()||active==null)return;
        var value=engine.ObexFtpCurrent();if(value.Id!=active)return;
        progress.Value=value.Total is >0?(int)Math.Clamp(value.Bytes*1000/value.Total.Value,0,1000):0;
        status.Text=value.State+" · "+value.Bytes.ToString("N0")+" Bytes"+
            (value.Tree?$" · {value.FilesCompleted}/{value.TotalFiles} Files":"")+(value.CurrentFile==null?"":" · "+value.CurrentFile)+
            (value.Staging==null?"":(" " + I18n.Get("· Intermediate folders", "e356fe6d0c57") + " ")+value.Staging)+(value.Issue==null?"":" · "+value.Issue);
        if(value.State is "completed" or "failed" or "cancelled" or "received" or "sent" or "saved-unindexed" or "partial" or "publication-unknown" or "staging-unknown")
        {
            active=null;Buttons();
            string result=status.Text;
            if(Current!=null&&value.State is ("completed" or "received" or "sent" or "saved-unindexed"))
            {
                await Run(()=>Browse(path));
                if(!IsDisposed)status.Text=result+" · "+status.Text;
            }
        }
    }
}
